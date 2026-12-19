using System;
using System.Collections.Generic;
using System.Reflection;
using Behaviour.Crew;
using Behaviour.Equipment.Module;
using HarmonyLib;
using Source.Item;
using Source.Personnel;
using Source.Player;
using Source.SpaceShip;
using UnityEngine;
using WingCommander.Core;
using SpaceShipUnit = Behaviour.Unit.SpaceShip;

namespace WingCommander.Runtime;

/// <summary>
/// Who counts as a Wing Commander escort, cached for hot paths, plus the stat boosts the tree adds.
/// An escort is a non-flagship Personal Fleet wingman, or a carrier fighter whose carrier is the flagship
/// or a wingman. Stat boosts are vanilla derived boosts, rebuilt whenever the inputs change.
/// </summary>
internal static class WingCommanderEffects
{
    private const string SourcePrefix = "wing-commander:";

    private static HashSet<SpaceShipData> _escorts = new HashSet<SpaceShipData>();
    private static HashSet<SpaceShipData> _oversightMining = new HashSet<SpaceShipData>();
    private static HashSet<SpaceShipData> _oversightSalvage = new HashSet<SpaceShipData>();
    private static HashSet<SpaceShipData> _lastRebuilt = new HashSet<SpaceShipData>();
    private static SpaceShipData _lastFlagship;
    private static long _signature;

    private static int _flagshipTargetFrame = -1;
    private static Component _flagshipTarget;

    private static readonly MethodInfo AddSkillNodeStatBoosts = AccessTools.Method(typeof(SpaceShipData), "AddSkillNodeStatBoosts",
        new[] { typeof(SkilltreeNode), typeof(string), typeof(int) });
    private static readonly MethodInfo AddMasteryStatBoosts = AccessTools.Method(typeof(SpaceShipData), "AddMasteryStatBoosts",
        new[] { typeof(Skilltree), typeof(int), typeof(string) });

    // Cached ranks, refreshed every tick, for patches on hot paths.
    public static int CoordinatedFireRank { get; private set; }
    public static int FormationDrivesRank { get; private set; }
    public static bool OversightActive { get; private set; }
    public static int ActiveEscortsInSpace { get; private set; }

    public static bool IsEscortCached(SpaceShipData ship) => ship != null && _escorts.Contains(ship);

    public static bool IsOversightCached(SpaceShipData ship, Skilltree tree)
    {
        if (ship == null || tree == null) return false;
        if (tree == WingCommanderTree.MiningTree) return _oversightMining.Contains(ship);
        if (tree == WingCommanderTree.SalvagingTree) return _oversightSalvage.Contains(ship);
        return false;
    }

    public static void Reset()
    {
        _escorts = new HashSet<SpaceShipData>();
        _oversightMining = new HashSet<SpaceShipData>();
        _oversightSalvage = new HashSet<SpaceShipData>();
        _lastRebuilt = new HashSet<SpaceShipData>();
        _lastFlagship = null;
        _signature = 0;
        CoordinatedFireRank = 0;
        FormationDrivesRank = 0;
        OversightActive = false;
        ActiveEscortsInSpace = 0;
    }

    /// <summary>Live check (not cached): is this ship a Wing Commander escort right now?</summary>
    public static bool IsEscort(GamePlayer player, SpaceShipData ship)
    {
        if (player == null || ship == null || !ship.isPlayer) return false;
        SpaceShipData flagship = player.currentSpaceShip;
        if (ship == flagship) return false;
        if (player.activeFleet.Contains(ship)) return true;
        if (!ship.IsCarrierAssigned) return false;
        if (flagship != null && flagship.guid == ship.carrierBayGuid) return true;
        foreach (var wingman in player.activeFleet)
            if (wingman != null && wingman != flagship && wingman.guid == ship.carrierBayGuid) return true;
        return false;
    }

    public static bool HasMatchingCaptain(SpaceShipData ship, Skilltree tree)
    {
        if (ship == null || !ship.IsShipCaptainActive) return false;
        var type = ship.ShipCaptainTreeType;
        if (tree == WingCommanderTree.MiningTree) return type == ShipCaptainTreeType.Mining;
        if (tree == WingCommanderTree.SalvagingTree) return type == ShipCaptainTreeType.Salvage;
        return false;
    }

    public static bool InSpace(SpaceShipData ship)
    {
        var unit = ship?.unit;
        return unit != null && unit && !unit.isDestroyed;
    }

    /// <summary>Called every tick: refreshes the escort cache and rebuilds boosts when any input changed.</summary>
    public static void Refresh(GamePlayer player)
    {
        var data = WingCommanderState.DataOf(player?.commander);
        if (player == null || data == null)
        {
            if (_signature != 0) Reset();
            return;
        }

        float scale = Plugin.Settings.Scale;
        float share = Plugin.Settings.OversightShare;
        int oversightRank = WingCommanderState.Rank(data, WingCommanderCatalog.CommandersOversight);
        CoordinatedFireRank = WingCommanderState.Rank(data, WingCommanderCatalog.CoordinatedFire);
        FormationDrivesRank = WingCommanderState.Rank(data, WingCommanderCatalog.FormationDrives);
        OversightActive = oversightRank > 0;

        var escorts = new HashSet<SpaceShipData>();
        var mining = new HashSet<SpaceShipData>();
        var salvage = new HashSet<SpaceShipData>();
        SpaceShipData flagship = player.currentSpaceShip;
        long sig = 17;
        int inSpace = 0;

        foreach (var ship in player.spaceShips)
        {
            if (!IsEscort(player, ship)) continue;
            escorts.Add(ship);
            bool space = InSpace(ship);
            if (space) inSpace++;
            bool commanded = ship.IsCommandedByPlayer;
            if (OversightActive && !commanded && !HasMatchingCaptain(ship, WingCommanderTree.MiningTree)) mining.Add(ship);
            if (OversightActive && !commanded && !HasMatchingCaptain(ship, WingCommanderTree.SalvagingTree)) salvage.Add(ship);
            sig = Mix(sig, ship.guid?.GetHashCode() ?? 0);
            sig = Mix(sig, (space ? 1 : 0) | (commanded ? 2 : 0) | (ship.IsShipCaptainActive ? 4 + 8 * (int)ship.ShipCaptainTreeType : 0));
        }

        _escorts = escorts;
        _oversightMining = mining;
        _oversightSalvage = salvage;
        ActiveEscortsInSpace = inSpace;

        sig = Mix(sig, flagship?.guid?.GetHashCode() ?? 0);
        sig = Mix(sig, inSpace);
        sig = Mix(sig, InSpace(flagship) ? 1 : 0);
        sig = Mix(sig, scale.GetHashCode());
        sig = Mix(sig, share.GetHashCode());
        sig = Mix(sig, data.masteryLevel);
        sig = Mix(sig, data.locked ? 1 : 0);
        foreach (var def in WingCommanderCatalog.Nodes)
            sig = Mix(sig, WingCommanderState.Rank(data, def.Id));
        if (OversightActive)
        {
            sig = MixTree(sig, player.commander, WingCommanderTree.MiningTree);
            sig = MixTree(sig, player.commander, WingCommanderTree.SalvagingTree);
        }

        if (sig == _signature) return;
        _signature = sig;
        RebuildAll(flagship, escorts);
    }

    private static void RebuildAll(SpaceShipData flagship, HashSet<SpaceShipData> escorts)
    {
        var targets = new HashSet<SpaceShipData>(escorts);
        targets.UnionWith(_lastRebuilt);
        if (flagship != null) targets.Add(flagship);
        if (_lastFlagship != null) targets.Add(_lastFlagship);

        foreach (var ship in targets)
        {
            try
            {
                ship.RebuildDerivedStatBoosts();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Wing Commander: could not rebuild stat boosts for a ship. {ex.Message}");
            }
        }

        _lastRebuilt = new HashSet<SpaceShipData>(escorts);
        _lastFlagship = flagship;
        Plugin.Debug($"Rebuilt Wing Commander boosts on {targets.Count} ship(s) ({escorts.Count} escort(s), {ActiveEscortsInSpace} in space).");
    }

    /// <summary>Postfix of <c>SpaceShipData.AddSubclassDerivedStatBoosts</c>.</summary>
    public static void AddDerivedBoosts(SpaceShipData ship)
    {
        GamePlayer player = GamePlayer.current;
        var data = WingCommanderState.DataOf(player?.commander);
        if (data == null || data.locked || ship == null) return;
        float scale = Plugin.Settings.Scale;

        if (ship == player.currentSpaceShip)
        {
            int presence = WingCommanderState.Rank(data, WingCommanderCatalog.FlagshipPresence);
            float bonus = presence > 0 ? WingCommanderMath.FlagshipPresence(presence, AnyEscortInSpace(player), scale) : 0f;
            if (bonus > 0f)
            {
                string name = NodeName(WingCommanderCatalog.FlagshipPresence);
                Multiply(ship, "presence-power", name, EquipStat.CombatPower, bonus);
                Multiply(ship, "presence-hull", name, EquipStat.HullHP, bonus);
                Multiply(ship, "presence-armor", name, EquipStat.ArmorHP, bonus);
                Multiply(ship, "presence-shield", name, EquipStat.ShieldHP, bonus);
            }
            return;
        }

        if (!IsEscort(player, ship)) return;

        float formation = WingCommanderMath.Pct(WingCommanderState.Rank(data, WingCommanderCatalog.FormationDrives), WingCommanderMath.FormationDrivesPerRank, scale);
        Multiply(ship, "formation-thrust", NodeName(WingCommanderCatalog.FormationDrives), EquipStat.Thrust, formation);

        float harmonics = WingCommanderMath.Pct(WingCommanderState.Rank(data, WingCommanderCatalog.FleetShieldHarmonics), WingCommanderMath.ShieldHarmonicsPerRank, scale);
        Multiply(ship, "harmonics-shield", NodeName(WingCommanderCatalog.FleetShieldHarmonics), EquipStat.ShieldHP, harmonics);
        Multiply(ship, "harmonics-armor", NodeName(WingCommanderCatalog.FleetShieldHarmonics), EquipStat.ArmorHP, harmonics);

        float fire = WingCommanderMath.Pct(WingCommanderState.Rank(data, WingCommanderCatalog.CoordinatedFire), WingCommanderMath.CoordinatedFirePerRank, scale);
        Multiply(ship, "fire-power", NodeName(WingCommanderCatalog.CoordinatedFire), EquipStat.CombatPower, fire);

        float logistics = WingCommanderMath.Pct(WingCommanderState.Rank(data, WingCommanderCatalog.FieldLogistics), WingCommanderMath.FieldLogisticsPerRank, scale);
        string logisticsName = NodeName(WingCommanderCatalog.FieldLogistics);
        Multiply(ship, "logistics-hull-regen", logisticsName, EquipStat.HullRegen, logistics);
        Multiply(ship, "logistics-hull-regen-pct", logisticsName, EquipStat.HullRegenPercentage, logistics);
        Multiply(ship, "logistics-shield-regen", logisticsName, EquipStat.ShieldRegen, logistics);
        Multiply(ship, "logistics-shield-recharge", logisticsName, EquipStat.ShieldRechargeRate, logistics);
        Multiply(ship, "logistics-cargo", logisticsName, EquipStat.CargoCapacity, logistics);

        float mastery = WingCommanderMath.MasteryBonus(WingCommanderState.MasteryLevel(data), scale);
        Multiply(ship, "mastery-hull", "@" + WingCommanderStrings.MasteryKey, EquipStat.HullHP, mastery);
        Multiply(ship, "mastery-shield", "@" + WingCommanderStrings.MasteryKey, EquipStat.ShieldHP, mastery);

        if (WingCommanderState.Rank(data, WingCommanderCatalog.TaskForceDoctrine) > 0 && InSpace(ship) && InSpace(player.currentSpaceShip))
        {
            float taskForce = WingCommanderMath.Pct(1, WingCommanderMath.TaskForceBonus, scale);
            string name = NodeName(WingCommanderCatalog.TaskForceDoctrine);
            ship.SetStatBoost(SourcePrefix + "taskforce-attack-speed", name, EquipStat.AttackSpeed, taskForce, 1f, 1, int.MaxValue, null, derived: true);
            Multiply(ship, "taskforce-mining", name, EquipStat.MiningPower, taskForce);
            Multiply(ship, "taskforce-salvage", name, EquipStat.SalvagePower, taskForce);
        }

        if (WingCommanderState.Rank(data, WingCommanderCatalog.CommandersOversight) > 0 && !ship.IsCommandedByPlayer)
        {
            AddOversight(ship, player.commander, WingCommanderTree.MiningTree, "mining");
            AddOversight(ship, player.commander, WingCommanderTree.SalvagingTree, "salvage");
        }
    }

    private static void AddOversight(SpaceShipData ship, CaptainData commander, Skilltree tree, string key)
    {
        if (tree == null || HasMatchingCaptain(ship, tree) || AddSkillNodeStatBoosts == null || AddMasteryStatBoosts == null) return;
        var treeData = commander?.GetSkillTreeData(tree);
        if (treeData == null || treeData.locked) return;
        float scale = Plugin.Settings.Scale;
        float share = Plugin.Settings.OversightShare;

        foreach (var node in tree.allNodes)
        {
            int rank = WingCommanderMath.OversightRanks(treeData.GetCurrentPoints(node), share, scale);
            if (rank > 0)
                AddSkillNodeStatBoosts.Invoke(ship, new object[] { node, SourcePrefix + "oversight-" + key, rank });
        }

        int stacks = WingCommanderMath.OversightMasteryStacks(treeData.masteryLevel, share, scale);
        if (stacks > 0)
            AddMasteryStatBoosts.Invoke(ship, new object[] { tree, stacks, SourcePrefix + "oversight-mastery" });
    }

    /// <summary>Flagship Presence condition: at least one wingman or carrier fighter is deployed and alive.</summary>
    private static bool AnyEscortInSpace(GamePlayer player)
    {
        foreach (var ship in player.spaceShips)
            if (IsEscort(player, ship) && InSpace(ship)) return true;
        return false;
    }

    /// <summary>The flagship's current combat target, looked up once per frame.</summary>
    public static Component FlagshipTarget()
    {
        int frame = Time.frameCount;
        if (frame == _flagshipTargetFrame) return _flagshipTarget;
        _flagshipTargetFrame = frame;
        _flagshipTarget = null;
        SpaceShipUnit flagship = GameplayManager.Instance != null ? GameplayManager.Instance.spaceShip : null;
        if (flagship != null)
        {
            var module = flagship.GetModule<CombatModule>();
            if (module != null) _flagshipTarget = module.priorityTarget;
        }
        return _flagshipTarget;
    }

    private static void Multiply(SpaceShipData ship, string id, string displayName, EquipStat stat, float bonus)
    {
        if (bonus <= 0f) return;
        ship.SetStatBoost(SourcePrefix + id, displayName, stat, 0f, 1f + bonus, 1, int.MaxValue, null, derived: true);
    }

    private static string NodeName(string nodeId) => "@" + WingCommanderCatalog.TreeId + nodeId + "Name";

    private static long Mix(long hash, int value) => unchecked(hash * 31 + value);

    private static long MixTree(long hash, CaptainData commander, Skilltree tree)
    {
        var treeData = commander?.GetSkillTreeData(tree);
        if (treeData == null) return Mix(hash, -1);
        hash = Mix(hash, treeData.masteryLevel);
        foreach (var node in tree.allNodes)
            hash = Mix(hash, treeData.GetCurrentPoints(node));
        return hash;
    }
}

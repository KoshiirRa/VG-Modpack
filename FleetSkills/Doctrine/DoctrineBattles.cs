using System.Collections.Generic;
using System.Linq;
using Source.Galaxy;
using Source.Player;
using Source.Simulation.Story;

namespace FleetSkills.Doctrine;

/// <summary>
/// Battle context helpers and per-engagement effect snapshots. Hull, damage and intercept bonuses are
/// fixed when an engagement starts (agreed spec, decision 6): the first time a battle asks for doctrine
/// values we capture the live values and reuse them until the battle ends. Snapshots are in memory
/// only; after a load they are re-captured from the loaded ranks, which match the ranks at save time.
/// </summary>
public static class DoctrineBattles
{
    private const int PruneThreshold = 32;

    private static readonly Dictionary<string, DoctrineEffectValues> Snapshots = new();

    public static BattleManager Manager => GamePlayer.current?.GetStoryteller<LivingUniverse>()?.battleManager;

    public static void ClearSnapshots()
    {
        Snapshots.Clear();
    }

    /// <summary>Effect values fixed for this battle. Falls back to live values when the battle has no id.</summary>
    public static DoctrineEffectValues Snapshot(BattleInstance battle)
    {
        if (!DoctrineRuntime.Enabled) return DoctrineEffectValues.None;
        if (battle == null || string.IsNullOrEmpty(battle.battleId)) return DoctrineRuntime.Live;

        if (!Snapshots.TryGetValue(battle.battleId, out var values))
        {
            values = DoctrineRuntime.Live;
            Snapshots[battle.battleId] = values;
            if (Snapshots.Count > PruneThreshold) Prune();
            Plugin.Debug($"Snapshot taken for battle {battle.battleId} ({battle.stage}).");
        }
        return values;
    }

    private static void Prune()
    {
        var active = Manager?.activeBattles;
        if (active == null) return;
        var live = new HashSet<string>(active.Select(b => b.battleId));
        foreach (var id in Snapshots.Keys.Where(id => !live.Contains(id)).ToList())
            Snapshots.Remove(id);
    }

    public static bool IsFriendlyOwner(string factionId)
    {
        if (string.IsNullOrEmpty(factionId)) return false;
        Faction faction = Faction.Get(factionId);
        return faction != null && EmpireFleets.IsFriendly(faction);
    }

    /// <summary>Owner of the thing a battle fights over (the raided station's owner or the besieged system's owner).</summary>
    public static string GetTargetOwnerId(BattleInstance battle)
    {
        if (battle == null) return null;
        if (!string.IsNullOrEmpty(battle.targetOwnerFactionId)) return battle.targetOwnerFactionId;
        return BattleManager.GetTargetSystem(battle)?.faction?.identifier;
    }

    /// <summary>A battle where a hostile force attacks something a friendly faction (the player or an ally) owns.</summary>
    public static bool IsFriendlyDefense(BattleInstance battle)
    {
        if (battle == null) return false;
        if (battle.attackerFactionId == Faction.player.identifier) return false;
        if (battle.stage == BattleStage.FleetClash) return false;
        return IsFriendlyOwner(GetTargetOwnerId(battle));
    }

    /// <summary>
    /// Finds the battle a player Empire Fleet is fighting in. <paramref name="attacking"/> is true when the
    /// fleet is on the attacking side (lead attacker or supporter).
    /// </summary>
    public static BattleInstance FindBattle(ConquestFleet fleet, out bool attacking)
    {
        attacking = false;
        var battles = Manager?.activeBattles;
        if (fleet == null || battles == null || battles.Count == 0) return null;

        foreach (var battle in battles)
        {
            if (battle.HasAttacker(fleet.guid))
            {
                attacking = true;
                return battle;
            }
        }
        foreach (var battle in battles)
        {
            if (battle.defenderFleetGuid == fleet.guid) return battle;
        }
        return BattleManager.GetDefendedBattle(fleet);
    }

    /// <summary>True when <paramref name="system"/> has a siege or raid underway against a friendly owner.</summary>
    public static bool IsFriendlyBattleSystem(SystemMapData system)
    {
        if (system == null) return false;
        var battles = Manager?.activeBattles;
        if (battles == null) return false;
        foreach (var battle in battles)
        {
            if (battle.targetSystemGuid == system.guid && IsFriendlyDefense(battle))
                return true;
        }
        return false;
    }

    public static bool IsFriendlySystem(ConquestFleet fleet)
    {
        Faction owner = fleet?.conquestSystem?.faction;
        return owner != null && EmpireFleets.IsFriendly(owner);
    }
}

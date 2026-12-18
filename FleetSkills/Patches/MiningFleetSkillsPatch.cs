using System;
using System.Collections.Generic;
using System.Reflection;
using Behaviour.Crew;
using Behaviour.Equipment.Turret;
using Behaviour.Mining;
using Behaviour.UI.Side_Menu.SideTabs;
using Behaviour.Unit;
using Behaviour.Weapons;
using HarmonyLib;
using Source.Personnel;
using Source.Player;
using Source.SpaceShip;
using Source.Util;

namespace FleetSkills.Patches;

internal static class MiningFleetHelpers
{
    private static readonly MethodInfo? GetCrewSkillRanksMethod =
        AccessTools.Method(typeof(SpaceShipData), "GetCrewSkillRanks", new[] { typeof(SkilltreeNode) });

    private static readonly MethodInfo? AddSkillNodeStatBoostsMethod =
        AccessTools.Method(typeof(SpaceShipData), "AddSkillNodeStatBoosts", new[] { typeof(SkilltreeNode), typeof(string), typeof(int) });

    private static readonly MethodInfo? AddMasteryStatBoostsMethod =
        AccessTools.Method(typeof(SpaceShipData), "AddMasteryStatBoosts", new[] { typeof(SkillTreeData) });

    internal static bool IsNonFlagshipPlayerShip(SpaceShipData? data)
    {
        return data != null
            && data.isPlayer
            && !data.IsCommandedByPlayer
            && GamePlayer.current != null;
    }

    internal static bool IsNonFlagshipPlayerUnit(AbstractUnit? unit)
    {
        return unit is SpaceShip ship && IsNonFlagshipPlayerShip(ship.spaceShipData);
    }

    internal static SkillTreeData? GetMiningSkillTree(CaptainData? commander)
    {
        if (commander == null)
            return null;

        Skilltree? miningTree = SkilltreeNode.miningBasicScanning?.parent;
        foreach (SkillTreeData treeData in commander.skillTrees)
        {
            if (treeData?.skilltree == null)
                continue;

            if (miningTree != null && treeData.skilltree == miningTree)
                return treeData;

            if (string.Equals(treeData.skilltree.identifier, "Mining", StringComparison.OrdinalIgnoreCase))
                return treeData;
        }

        return null;
    }

    internal static void ApplyMiningTreeStatBoosts(SpaceShipData shipData)
    {
        if (!Plugin.EnableMiningTree.Value || !IsNonFlagshipPlayerShip(shipData))
            return;

        CaptainData? commander = GamePlayer.current?.commander;
        SkillTreeData? miningTree = GetMiningSkillTree(commander);
        if (miningTree == null)
            return;

        if (GetCrewSkillRanksMethod == null || AddSkillNodeStatBoostsMethod == null)
        {
            Plugin.Log.LogError("Failed to reflect SpaceShipData skill boost methods.");
            return;
        }

        int appliedNodes = 0;
        foreach (KeyValuePair<SkilltreeNode, int> activatedSkill in miningTree.GetActivatedSkills())
        {
            int crewRanks = (int)(GetCrewSkillRanksMethod.Invoke(shipData, new object[] { activatedSkill.Key }) ?? 0);
            int totalRanks = activatedSkill.Value + crewRanks;
            if (totalRanks > 0)
            {
                AddSkillNodeStatBoostsMethod.Invoke(shipData, new object[] { activatedSkill.Key, "commander", totalRanks });
                appliedNodes++;
            }
        }

        if (Plugin.IncludeMiningMastery.Value && AddMasteryStatBoostsMethod != null)
        {
            AddMasteryStatBoostsMethod.Invoke(shipData, new object[] { miningTree });
        }

        if (Plugin.DebugLogging.Value)
        {
            Plugin.Log.LogInfo($"Applied Mining tree ({appliedNodes} nodes, mastery={Plugin.IncludeMiningMastery.Value}) to fleet ship '{shipData.name}' ({shipData.guid}).");
        }
    }

    internal static void RefreshAllFleetShips()
    {
        GamePlayer? player = GamePlayer.current;
        if (player == null)
            return;

        int refreshed = 0;
        foreach (SpaceShipData shipData in player.spaceShips)
        {
            if (!IsNonFlagshipPlayerShip(shipData))
                continue;

            shipData.RebuildDerivedStatBoosts();
            if (shipData.unit is SpaceShip liveShip)
            {
                liveShip.CalculateStats();
            }
            refreshed++;
        }

        if (Plugin.DebugLogging.Value && refreshed > 0)
        {
            Plugin.Log.LogInfo($"Refreshed Mining skill stats on {refreshed} non-flagship fleet ship(s).");
        }
    }
}

[HarmonyPatch(typeof(SpaceShipData), "AddSubclassDerivedStatBoosts")]
internal static class SpaceShipData_AddSubclassDerivedStatBoosts_Patch
{
    private static void Postfix(SpaceShipData __instance)
    {
        MiningFleetHelpers.ApplyMiningTreeStatBoosts(__instance);
    }
}

[HarmonyPatch(typeof(MiningSkills), nameof(MiningSkills.IsCommandedMiningHit))]
internal static class MiningSkills_IsCommandedMiningHit_Patch
{
    private static void Postfix(DamageData damage, ref bool __result)
    {
        if (__result || !Plugin.EnableMiningTree.Value || !Plugin.IncludeMiningBehaviors.Value)
            return;

        if (damage != null
            && !damage.isSecondaryHit
            && damage.sourceTurret is AbstractMiningTurret
            && MiningFleetHelpers.IsNonFlagshipPlayerUnit(damage.sourceUnit))
        {
            __result = true;
        }
    }
}

[HarmonyPatch(typeof(MiningSkills), nameof(MiningSkills.CombatShare))]
internal static class MiningSkills_CombatShare_Patch
{
    private static void Postfix(AbstractTurret turret, ref float __result)
    {
        if (!Plugin.EnableMiningTree.Value || !Plugin.IncludeMiningBehaviors.Value)
            return;

        if (turret is AbstractMiningTurret && MiningFleetHelpers.IsNonFlagshipPlayerUnit(turret.parent))
        {
            __result = MiningSkillMath.CombatShare(
                MiningSkills.Has(SkilltreeNode.miningCombatShare),
                MiningSkills.Has(SkilltreeNode.miningCombatShare2));
        }
    }
}

[HarmonyPatch(typeof(AbstractMiningTurret), "ResonanceYield")]
internal static class AbstractMiningTurret_ResonanceYield_Patch
{
    private static void Postfix(AbstractMiningTurret __instance, ref float __result)
    {
        if (!Plugin.EnableMiningTree.Value || !Plugin.IncludeMiningBehaviors.Value)
            return;

        if (__result == 0f && MiningFleetHelpers.IsNonFlagshipPlayerUnit(__instance.parent))
        {
            __result = AsteroidYieldStacks.BonusFor(__instance.asteroidTarget);
        }
    }
}

[HarmonyPatch(typeof(SkillNodeData), nameof(SkillNodeData.InvestSkillPoints))]
internal static class SkillNodeData_InvestSkillPoints_Patch
{
    private static void Postfix(bool __result)
    {
        if (__result)
        {
            MiningFleetHelpers.RefreshAllFleetShips();
        }
    }
}

[HarmonyPatch(typeof(SkillNodeData), nameof(SkillNodeData.RemoveSkillPoints))]
internal static class SkillNodeData_RemoveSkillPoints_Patch
{
    private static void Postfix(bool __result)
    {
        if (__result)
        {
            MiningFleetHelpers.RefreshAllFleetShips();
        }
    }
}

[HarmonyPatch(typeof(ResetSkilltrees), nameof(ResetSkilltrees.ResetSkillTrees))]
internal static class ResetSkilltrees_ResetSkillTrees_Patch
{
    private static void Postfix()
    {
        MiningFleetHelpers.RefreshAllFleetShips();
    }
}

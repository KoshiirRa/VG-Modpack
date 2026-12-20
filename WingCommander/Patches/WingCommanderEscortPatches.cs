using Behaviour.Crew;
using Behaviour.Dungeon;
using Behaviour.Unit;
using Behaviour.Weapons;
using HarmonyLib;
using Source.Personnel;
using Source.Player;
using Source.SpaceShip;
using WingCommander.Core;
using WingCommander.Runtime;
using SpaceShipUnit = Behaviour.Unit.SpaceShip;

namespace WingCommander.Patches;

/// <summary>Stat boosts on escorts and the flagship (Formation Drives, Fleet Shield Harmonics, Coordinated Fire,
/// Field Logistics, Flagship Presence, Task Force Doctrine, Commander's Oversight boosts, mastery passive).</summary>
[HarmonyPatch]
internal static class WingCommanderStatPatches
{
    [HarmonyPatch(typeof(SpaceShipData), "AddSubclassDerivedStatBoosts")]
    [HarmonyPostfix]
    private static void SpaceShipData_AddSubclassDerivedStatBoosts_Postfix(SpaceShipData __instance)
    {
        if (!WingCommanderState.Active) return;
        try
        {
            WingCommanderEffects.AddDerivedBoosts(__instance);
        }
        catch (System.Exception ex)
        {
            Plugin.Log.LogWarning($"Wing Commander stat boosts failed for a ship. {ex.Message}");
        }
    }
}

/// <summary>Coordinated Fire: extra damage from escorts against the flagship's current target.</summary>
[HarmonyPatch]
internal static class WingCommanderCombatPatches
{
    [HarmonyPatch(typeof(AbstractUnit), "DamageResistMultiplier")]
    [HarmonyPostfix]
    private static void AbstractUnit_DamageResistMultiplier_Postfix(AbstractUnit __instance, DamageData damageData, ref float __result)
    {
        int ranks = WingCommanderEffects.CoordinatedFireRank;
        if (ranks <= 0 || damageData == null) return;
        if (!(damageData.sourceUnit is SpaceShipUnit source) || !WingCommanderEffects.IsEscortCached(source.spaceShipData)) return;
        var target = WingCommanderEffects.FlagshipTarget();
        if (target == null || target != __instance) return;
        __result *= 1f + WingCommanderMath.Pct(ranks, WingCommanderMath.CoordinatedFireTargetPerRank, Plugin.Settings.Scale);
    }
}

/// <summary>Wing Commander mastery XP (decision 2a) and Officer Mentorship.</summary>
[HarmonyPatch]
internal static class WingCommanderMasteryPatches
{
    /// <summary>Escort activity adds the same XP to Wing Commander mastery; vanilla trees keep theirs.</summary>
    [HarmonyPatch(typeof(SpaceShipData), nameof(SpaceShipData.AddCrewExperience))]
    [HarmonyPostfix]
    private static void SpaceShipData_AddCrewExperience_Postfix(SpaceShipData __instance, float experience)
    {
        if (experience <= 0f || float.IsNaN(experience)) return;
        GamePlayer player = GamePlayer.current;
        var data = WingCommanderState.DataOf(player?.commander);
        if (data == null || data.locked) return;
        if (!WingCommanderEffects.IsEscortCached(__instance) && !WingCommanderEffects.IsEscort(player, __instance)) return;
        data.AddMasteryXp(experience);
    }

    [HarmonyPatch(typeof(SpaceShipData), "GiveShipCaptainExperience")]
    [HarmonyPrefix]
    private static void SpaceShipData_GiveShipCaptainExperience_Prefix(SpaceShipData __instance, ref float experience)
    {
        if (experience <= 0f || !WingCommanderState.Active) return;
        int ranks = WingCommanderState.Rank(WingCommanderCatalog.OfficerMentorship);
        if (ranks <= 0 || !__instance.IsShipCaptainActive) return;
        experience *= 1f + WingCommanderMath.Pct(ranks, WingCommanderMath.OfficerMentorshipPerRank, Plugin.Settings.Scale);
    }
}

/// <summary>
/// Boarding Support modifies vanilla's Personal Fleet boarding reinforcements (<c>DungeonOperation</c>). When a
/// boarding starts and a Personal Fleet ship within 200 units carries at least <c>clamp(size tier, 3, 8)</c>
/// marines, vanilla rolls <c>GetFleetReinforcementChance</c> (20%, or 30% with enemy reinforcements). On a
/// success the nearest such ship flies over at 30% of the estimated duration and sends that many marines
/// through <c>DispatchFleetReinforcer</c>. This tree adds percentage points to the roll and raises the
/// marine count at dispatch. <c>GetFleetReinforcementMarines</c> is not patched because it also sets the
/// eligibility threshold, so raising it would make fewer ships eligible.
/// </summary>
[HarmonyPatch]
internal static class WingCommanderBoardingPatches
{
    [HarmonyPatch(typeof(DungeonOperation), nameof(DungeonOperation.GetFleetReinforcementChance))]
    [HarmonyPostfix]
    private static void DungeonOperation_GetFleetReinforcementChance_Postfix(ref float __result)
    {
        if (!WingCommanderState.Active) return;
        int ranks = WingCommanderState.Rank(WingCommanderCatalog.BoardingSupport);
        __result = WingCommanderMath.ReinforcementChance(__result, ranks, Plugin.Settings.Scale);
    }

    [HarmonyPatch(typeof(DungeonOperation), "DispatchFleetReinforcer")]
    [HarmonyPrefix]
    private static void DungeonOperation_DispatchFleetReinforcer_Prefix(SpaceShipUnit fleetShip, ref int marines)
    {
        if (!WingCommanderState.Active || fleetShip == null) return;
        int ranks = WingCommanderState.Rank(WingCommanderCatalog.BoardingSupport);
        var data = fleetShip.spaceShipData;
        if (ranks <= 0 || data?.crewData == null || !WingCommanderEffects.IsEscort(GamePlayer.current, data)) return;
        marines = WingCommanderMath.ReinforcementMarines(marines, ranks, Plugin.Settings.Scale, data.crewData.GetCrewCount("Marine"));
    }
}

/// <summary>Commander's Oversight (decision 5a): escorts without a matching Ship Captain inherit a share of
/// the Commander's Mining and Salvaging ranks, judged per tree. Covers every proc that reads
/// <c>SkilltreeNode.PointsFor(unit)</c>.</summary>
[HarmonyPatch]
internal static class WingCommanderOversightPatches
{
    [HarmonyPatch(typeof(SpaceShipData), nameof(SpaceShipData.SkillPointsOn))]
    [HarmonyPostfix]
    private static void SpaceShipData_SkillPointsOn_Postfix(SpaceShipData __instance, SkilltreeNode node, ref int __result)
    {
        if (!WingCommanderEffects.OversightActive || node == null) return;
        Skilltree tree = node.parent;
        if (tree == null || !WingCommanderEffects.IsOversightCached(__instance, tree)) return;
        int commanderRank = node.investedPoints;
        if (commanderRank <= 0) return;
        __result += WingCommanderMath.OversightRanks(commanderRank, Plugin.Settings.OversightShare, Plugin.Settings.Scale);
    }
}

using FleetSkills.Doctrine;
using HarmonyLib;
using Source.Galaxy;

namespace FleetSkills.Patches;

/// <summary>
/// Empire Fleet battle strength: Home Turf (defending friendly systems), Spearhead (attacking enemy
/// systems), Grand Admiral (3+ size classes) and Combined Arms (doubled Fleet Mix bonus). Inside a battle
/// the values come from that battle's snapshot; outside one (map tooltips, AI target scoring) they are live.
/// </summary>
[HarmonyPatch]
internal static class DoctrineBattleStrengthPatches
{
    private static DoctrineEffectValues Resolve(ConquestFleet fleet, out BattleInstance battle, out bool attacking)
    {
        battle = DoctrineBattles.FindBattle(fleet, out attacking);
        return battle != null ? DoctrineBattles.Snapshot(battle) : DoctrineRuntime.Live;
    }

    [HarmonyPatch(typeof(FleetMixBonus), nameof(FleetMixBonus.Get))]
    [HarmonyPostfix]
    private static void FleetMixBonus_Get_Postfix(ConquestFleet fleet, ref float __result)
    {
        if (__result <= 0f || !DoctrineRuntime.Enabled || fleet == null || !fleet.isEmpireFleet) return;
        float mult = Resolve(fleet, out _, out _).CombinedArmsMultiplier;
        if (mult > 1f) __result *= mult;
    }

    [HarmonyPatch(typeof(FleetMixBonus), nameof(FleetMixBonus.GetBattleStrength))]
    [HarmonyPostfix]
    private static void FleetMixBonus_GetBattleStrength_Postfix(ConquestFleet fleet, ref float __result)
    {
        if (!DoctrineRuntime.Enabled || fleet == null || !fleet.isEmpireFleet || fleet.totalPoints <= 0) return;

        var values = Resolve(fleet, out var battle, out bool attacking);
        float bonus = 0f;

        if (battle != null)
        {
            if (attacking)
            {
                if (values.SpearheadBonus > 0f && !DoctrineBattles.IsFriendlyOwner(DoctrineBattles.GetTargetOwnerId(battle)))
                    bonus += values.SpearheadBonus;
            }
            else if (values.HomeTurfBonus > 0f && DoctrineBattles.IsFriendlyOwner(DoctrineBattles.GetTargetOwnerId(battle)))
            {
                bonus += values.HomeTurfBonus;
            }
        }
        else if (values.HomeTurfBonus > 0f && fleet.state != ConquestFleetState.Traveling && DoctrineBattles.IsFriendlySystem(fleet))
        {
            // Standing defense of a friendly system (counts toward the system's defense strength).
            bonus += values.HomeTurfBonus;
        }

        if (values.GrandAdmiralBonus > 0f && FleetMixBonus.CountSizes(fleet) >= 3)
            bonus += values.GrandAdmiralBonus;

        if (bonus > 0f)
            __result += fleet.totalPoints * bonus;
    }
}

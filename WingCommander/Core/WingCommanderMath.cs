using System;

namespace WingCommander.Core;

/// <summary>
/// Pure effect math for Wing Commander. Every numeric effect, including the mastery passive and the
/// Commander's Oversight share, is multiplied by <c>GlobalScaleMultiplier</c> (0.25-3.0). Whole-number
/// bonuses round half away from zero with at least 1 per invested node. Wing Commander only adds
/// bonuses, so no value can reach zero or go negative at any scale.
/// </summary>
public static class WingCommanderMath
{
    public const float MinScale = 0.25f;
    public const float MaxScale = 3.0f;
    public const float DefaultOversightShare = 0.5f;

    // Core coordination and budget (tiers 1-4)
    public const float BudgetPerRank = 0.05f;
    public const float EscortShipsPerRank = 1f;
    public const float FormationDrivesPerRank = 0.06f;
    public const float ShieldHarmonicsPerRank = 0.05f;
    public const float CoordinatedFirePerRank = 0.04f;
    public const float CoordinatedFireTargetPerRank = 0.02f;
    public const float FieldLogisticsPerRank = 0.05f;

    // Synergy, captains and boarding (tiers 5-6)
    public const float FlagshipPresencePerRank = 0.02f;
    public const float OfficerMentorshipPerRank = 0.08f;
    public const float BoardingChancePerRank = 0.09f;
    public const float BoardingStrengthPerRank = 0.06f;

    // Keystones (tiers 7-8)
    public const float TaskForceBonus = 0.15f;

    // Mastery passive: +0.25% per level, +25% at level 100.
    public const float MasteryPerLevel = 0.0025f;

    /// <summary>Vanilla <c>DungeonOperation.GetFleetReinforcementChance</c>: 20%, or 30% when enemy reinforcements are coming.</summary>
    public const float VanillaReinforcementChance = 0.2f;
    public const float VanillaReinforcementChanceWithEnemyReinforcements = 0.3f;

    /// <summary>Reinforcement chance never rises above this, so a boarding still has a roll.</summary>
    public const float MaxReinforcementChance = 0.95f;

    public static float ClampScale(float scale)
    {
        if (float.IsNaN(scale) || float.IsInfinity(scale)) return 1f;
        return Math.Max(MinScale, Math.Min(MaxScale, scale));
    }

    /// <summary>Oversight share as configured, clamped to 0-1 (invalid values fall back to the default).</summary>
    public static float ClampShare(float share)
    {
        if (float.IsNaN(share) || float.IsInfinity(share)) return DefaultOversightShare;
        return Math.Max(0f, Math.Min(1f, share));
    }

    /// <summary>Percentage bonus for <paramref name="ranks"/> ranks: <c>ranks * perRank * scale</c>, never negative.</summary>
    public static float Pct(int ranks, float perRank, float scale)
    {
        if (ranks <= 0 || perRank <= 0f) return 0f;
        return ranks * perRank * ClampScale(scale);
    }

    /// <summary>
    /// Discrete bonus (ships): <c>round(ranks * perRank * scale)</c>, half away from zero, and at least 1
    /// when any rank is invested so a purchased rank never rounds to nothing.
    /// </summary>
    public static int ScaledCount(int ranks, float perRank, float scale)
    {
        if (ranks <= 0 || perRank <= 0f) return 0;
        int value = (int)Math.Round(ranks * perRank * ClampScale(scale), MidpointRounding.AwayFromZero);
        return Math.Max(1, value);
    }

    /// <summary>Cap bonus applied as a percentage of a base cap, floored and never below the base cap.</summary>
    public static int ScaleCap(int baseCap, float bonusFraction)
    {
        if (baseCap <= 0 || bonusFraction <= 0f || float.IsNaN(bonusFraction)) return baseCap;
        double scaled = Math.Floor(baseCap * (1.0 + bonusFraction) + 1e-6);
        return (int)Math.Min(int.MaxValue, Math.Max(baseCap, scaled));
    }

    /// <summary>Mastery passive fraction: <c>+0.25%</c> per mastery level, times scale.</summary>
    public static float MasteryBonus(int masteryLevel, float scale)
    {
        if (masteryLevel <= 0) return 0f;
        return Math.Min(masteryLevel, 100) * MasteryPerLevel * ClampScale(scale);
    }

    /// <summary>Personal Fleet point budget with Wingman Command Budget and the mastery passive.</summary>
    public static int PersonalPoints(int baseCap, int budgetRanks, int masteryLevel, float scale)
    {
        return ScaleCap(baseCap, Pct(budgetRanks, BudgetPerRank, scale) + MasteryBonus(masteryLevel, scale));
    }

    /// <summary>Personal Fleet ship cap with Expanded Escort Wing. A locked (0) cap stays locked.</summary>
    public static int PersonalShips(int baseCap, int escortRanks, float scale)
    {
        if (baseCap <= 0) return baseCap;
        long total = (long)baseCap + ScaledCount(escortRanks, EscortShipsPerRank, scale);
        return (int)Math.Min(int.MaxValue, total);
    }

    /// <summary>
    /// Flagship Presence: a flat <c>+2%</c> per rank (<c>+10%</c> at max rank, times scale) while at least one
    /// wingman or carrier fighter is deployed and alive. The number of escorts does not matter.
    /// </summary>
    public static float FlagshipPresence(int ranks, bool escortDeployed, float scale)
    {
        if (!escortDeployed) return 0f;
        return Pct(ranks, FlagshipPresencePerRank, scale);
    }

    /// <summary>
    /// Boarding Support: vanilla's Personal Fleet reinforcement chance (20%, or 30% with enemy reinforcements)
    /// plus <c>+9</c> percentage points per rank (<c>+45</c> at max rank, times scale), capped at 95%.
    /// A chance already above the cap is left alone.
    /// </summary>
    public static float ReinforcementChance(float baseChance, int ranks, float scale)
    {
        if (baseChance <= 0f || float.IsNaN(baseChance) || ranks <= 0) return baseChance;
        if (baseChance >= MaxReinforcementChance) return baseChance;
        return Math.Min(MaxReinforcementChance, baseChance + Pct(ranks, BoardingChancePerRank, scale));
    }

    /// <summary>
    /// Boarding Support: marines a reinforcing wingman sends (vanilla <c>clamp(size tier, 3, 8)</c>), raised by
    /// <c>+6%</c> per rank (<c>+30%</c> at max rank, times scale), rounded half away from zero and at least 1 more
    /// when any rank is invested. Limited to the marines the ship carries and never fewer than vanilla's count.
    /// </summary>
    public static int ReinforcementMarines(int baseMarines, int ranks, float scale, int availableMarines)
    {
        if (baseMarines <= 0 || ranks <= 0) return baseMarines;
        double scaled = Math.Round(baseMarines * (1.0 + Pct(ranks, BoardingStrengthPerRank, scale)), MidpointRounding.AwayFromZero);
        int boosted = (int)Math.Min(int.MaxValue, Math.Max(baseMarines + 1L, (long)scaled));
        return Math.Max(baseMarines, Math.Min(boosted, availableMarines));
    }

    /// <summary>
    /// Commander's Oversight: ranks of one Mining or Salvaging node an escort inherits.
    /// <c>ceil(rank * share * scale)</c>, at least 1, and never more than the commander's own rank.
    /// </summary>
    public static int OversightRanks(int commanderRank, float share, float scale)
    {
        if (commanderRank <= 0) return 0;
        float effective = ClampShare(ClampShare(share) * ClampScale(scale));
        int ranks = (int)Math.Ceiling(commanderRank * effective - 1e-6);
        return Math.Max(1, Math.Min(commanderRank, ranks));
    }

    /// <summary>Commander's Oversight: mastery passive stacks an escort inherits (0 at mastery 0).</summary>
    public static int OversightMasteryStacks(int masteryLevel, float share, float scale)
    {
        if (masteryLevel <= 0) return 0;
        return OversightRanks(masteryLevel, share, scale);
    }

    /// <summary>Points that must be spent in the tree (in lower tiers) before a node of this tier can take ranks.</summary>
    public static int RequiredPointsForTier(int tier)
    {
        if (tier <= 2) return 0;
        if (tier <= 4) return 5;
        if (tier <= 6) return 10;
        return 20;
    }
}

using System;

namespace FleetSkills.Doctrine;

/// <summary>
/// Pure effect math for Empire Doctrine. Every numeric effect is multiplied by the global scale
/// (<c>GlobalScaleMultiplier</c>, 0.25-3.0). Reductions are clamped so a cost, interval or damage
/// factor never reaches zero or goes negative (agreed spec, decision 5).
/// </summary>
public static class DoctrineEffects
{
    public const float MinScale = 0.25f;
    public const float MaxScale = 3.0f;

    // Bastion
    public const float HomeTurfPerRank = 0.06f;
    public const float StationHullPerRank = 0.10f;
    public const float DeterrencePerRank = 0.10f;
    public const float GarrisonPerRank = 0.06f;
    public const float RapidResponseSpeed = 0.50f;
    public const float RapidResponseHops = 15f;

    // Armada
    public const float FleetBudgetPerRank = 0.05f;
    public const float ShipyardPerRank = 0.05f;
    public const float YardSpeedPerRank = 0.10f;
    public const float ReplacementPerRank = 0.10f;
    public const float CombinedArmsPerRank = 1.0f;

    // Admiralty
    public const float OfficerDiscountPerRank = 0.08f;
    public const float LogisticsHopsPerRank = 5f;
    public const float UpkeepPerRank = 0.05f;
    public const float SpearheadPerRank = 0.05f;
    public const float SpoilsPerRank = 0.05f;
    public const float GrandAdmiralBonus = 0.15f;

    /// <summary>Vanilla <c>FleetReplacements.RetrySeconds</c>.</summary>
    public const float BaseReplacementRetrySeconds = 60f;

    /// <summary>
    /// <c>FleetReplacements.Tick</c> is driven from <c>EmpireFleets.Tick</c>, which runs every
    /// <c>EmpireFleets.OrderCheckSeconds</c> (5s). A shorter interval can never fire sooner.
    /// </summary>
    public const float MinReplacementRetrySeconds = 5f;

    /// <summary>Smallest cost factor kept for credit-cost reductions (shipyards, upkeep).</summary>
    public const float MinCostFactor = 0.05f;

    /// <summary>Smallest damage factor kept for Garrison Readiness (90% max reduction).</summary>
    public const float MinDamageFactor = 0.10f;

    public static float ClampScale(float scale)
    {
        if (float.IsNaN(scale) || float.IsInfinity(scale)) return 1f;
        return Math.Max(MinScale, Math.Min(MaxScale, scale));
    }

    /// <summary>Returns the reduction fraction actually applied, capped so <c>1 - reduction &gt;= minFactor</c>.</summary>
    public static float ClampedReduction(float reduction, float minFactor)
    {
        if (reduction <= 0f) return 0f;
        return Math.Min(reduction, 1f - minFactor);
    }

    /// <summary>The multiplier left after a clamped reduction (always &gt;= minFactor and &gt; 0 when minFactor &gt; 0).</summary>
    public static float ReductionFactor(float reduction, float minFactor) => 1f - ClampedReduction(reduction, minFactor);

    /// <summary>
    /// Discrete bonus (slots, hops, captains): <c>round(ranks * perRank * scale)</c>, half away from zero,
    /// and at least 1 when any rank is invested so a purchased rank never rounds to nothing.
    /// </summary>
    public static int ScaledCount(int ranks, float perRank, float scale)
    {
        if (ranks <= 0) return 0;
        int value = (int)Math.Round(ranks * perRank * scale, MidpointRounding.AwayFromZero);
        return Math.Max(1, value);
    }

    /// <summary>Cap bonus applied as a percentage of a base cap, floored (used for Empire Fleet points and ships).</summary>
    public static int ScaleCap(int baseCap, float bonusFraction)
    {
        if (baseCap <= 0 || bonusFraction <= 0f) return baseCap;
        double scaled = Math.Floor(baseCap * (1.0 + bonusFraction) + 1e-6);
        return (int)Math.Min(int.MaxValue, Math.Max(baseCap, scaled));
    }

    /// <summary>Applies a cost factor, never returning less than 1 when the vanilla cost was positive.</summary>
    public static long ApplyCostFactor(long cost, float factor)
    {
        if (cost <= 0) return cost;
        double scaled = Math.Round(cost * (double)Math.Max(0f, factor));
        return Math.Max(1L, (long)Math.Min(long.MaxValue, scaled));
    }

    public static int ApplyCostFactor(int cost, float factor)
    {
        return (int)Math.Min(int.MaxValue, ApplyCostFactor((long)cost, factor));
    }

    public static float ReplacementRetrySeconds(int ranks, float scale)
    {
        float reduced = BaseReplacementRetrySeconds * (1f - ReplacementPerRank * ranks * scale);
        return Math.Max(MinReplacementRetrySeconds, Math.Min(BaseReplacementRetrySeconds, reduced));
    }

    public static DoctrineEffectValues Compute(DoctrineState state, float scale)
    {
        scale = ClampScale(scale);
        var v = new DoctrineEffectValues();
        if (state == null)
        {
            v.Scale = scale;
            v.StationHullMultiplier = 1f;
            v.DeterrenceMultiplier = 1f;
            v.GarrisonDamageFactor = 1f;
            v.RapidResponseSpeedMultiplier = 1f;
            v.ShipyardCostFactor = 1f;
            v.YardSpeedMultiplier = 1f;
            v.ReplacementRetrySeconds = BaseReplacementRetrySeconds;
            v.CombinedArmsMultiplier = 1f;
            v.PromoteCostFactor = 1f;
            v.UpkeepFactor = 1f;
            v.SpoilsMultiplier = 1f;
            return v;
        }

        int R(string id) => state.GetRank(id);

        v.Scale = scale;
        v.HomeTurfBonus = HomeTurfPerRank * R(DoctrineCatalog.HomeTurf) * scale;
        v.StationHullMultiplier = 1f + StationHullPerRank * R(DoctrineCatalog.StationHulls) * scale;
        v.DeterrenceMultiplier = 1f + DeterrencePerRank * R(DoctrineCatalog.Deterrence) * scale;
        v.GarrisonDamageFactor = ReductionFactor(GarrisonPerRank * R(DoctrineCatalog.GarrisonReadiness) * scale, MinDamageFactor);
        bool rapid = R(DoctrineCatalog.RapidResponse) > 0;
        v.RapidResponseSpeedMultiplier = rapid ? 1f + RapidResponseSpeed * scale : 1f;
        v.RapidResponseExtraHops = rapid ? ScaledCount(1, RapidResponseHops, scale) : 0;

        v.FleetBudgetBonus = FleetBudgetPerRank * R(DoctrineCatalog.FleetBudget) * scale;
        v.ShipyardCostFactor = ReductionFactor(ShipyardPerRank * R(DoctrineCatalog.Shipyards) * scale, MinCostFactor);
        v.ExtraFleetSlots = ScaledCount(R(DoctrineCatalog.AcceleratedSlots), 1f, scale);
        v.YardSpeedMultiplier = 1f + YardSpeedPerRank * R(DoctrineCatalog.YardSpeed) * scale;
        v.ReplacementRetrySeconds = ReplacementRetrySeconds(R(DoctrineCatalog.StandingReserves), scale);
        v.CombinedArmsMultiplier = R(DoctrineCatalog.CombinedArms) > 0 ? 1f + CombinedArmsPerRank * scale : 1f;

        // Promotion cost clamps at the 1-credit minimum in ApplyCostFactor, so the factor itself may reach 0.
        v.PromoteCostFactor = Math.Max(0f, 1f - OfficerDiscountPerRank * R(DoctrineCatalog.OfficerAcademy) * scale);
        v.ExtraShipCaptains = ScaledCount(R(DoctrineCatalog.OfficerAcademy), 1f, scale);
        v.ExtraOrderHops = ScaledCount(R(DoctrineCatalog.Logistics), LogisticsHopsPerRank, scale);
        v.UpkeepFactor = ReductionFactor(UpkeepPerRank * R(DoctrineCatalog.Logistics) * scale, MinCostFactor);
        v.SpearheadBonus = SpearheadPerRank * R(DoctrineCatalog.Spearhead) * scale;
        v.SpoilsMultiplier = 1f + SpoilsPerRank * R(DoctrineCatalog.ImperialSpoils) * scale;
        v.GrandAdmiralBonus = R(DoctrineCatalog.GrandAdmiral) > 0 ? GrandAdmiralBonus * scale : 0f;
        return v;
    }
}

/// <summary>Resolved effect values for one doctrine state at one scale. Immutable once computed.</summary>
public sealed class DoctrineEffectValues
{
    public static readonly DoctrineEffectValues None = DoctrineEffects.Compute(null, 1f);

    public float Scale { get; internal set; }

    public float HomeTurfBonus { get; internal set; }
    public float StationHullMultiplier { get; internal set; }
    public float DeterrenceMultiplier { get; internal set; }
    public float GarrisonDamageFactor { get; internal set; }
    public float RapidResponseSpeedMultiplier { get; internal set; }
    public int RapidResponseExtraHops { get; internal set; }

    public float FleetBudgetBonus { get; internal set; }
    public float ShipyardCostFactor { get; internal set; }
    public int ExtraFleetSlots { get; internal set; }
    public float YardSpeedMultiplier { get; internal set; }
    public float ReplacementRetrySeconds { get; internal set; }
    public float CombinedArmsMultiplier { get; internal set; }

    public float PromoteCostFactor { get; internal set; }
    public int ExtraShipCaptains { get; internal set; }
    public int ExtraOrderHops { get; internal set; }
    public float UpkeepFactor { get; internal set; }
    public float SpearheadBonus { get; internal set; }
    public float SpoilsMultiplier { get; internal set; }
    public float GrandAdmiralBonus { get; internal set; }
}

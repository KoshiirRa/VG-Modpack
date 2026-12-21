using System;
using System.Collections.Generic;
using Source.Item;

namespace CustomOutposts.Recycler;

/// <summary>What kind of input a recycling job breaks down.</summary>
public enum RecycleClass
{
    None = 0,
    Equipment = 1,
    Part = 2,
    Salvage = 3,
    Ship = 4,
}

/// <summary>Where a recycling job's input was taken from (and where it goes back to on cancel).</summary>
public enum RecycleSource
{
    Armory = 0,
    Storage = 1,
    Hangar = 2,
    DryDock = 3,
}

/// <summary>Why an item or ship cannot be recycled. <see cref="None"/> means it can.</summary>
public enum RecycleRefusal
{
    None = 0,
    Equipped,
    Favourite,
    Locked,
    NotRecyclable,
    TierTooLow,
    CurrentShip,
    ActiveFleet,
    Assigned,
    AwayForRepairs,
    OnMission,
    HasShipCaptain,
    HasOfficers,
    HasFighters,
    CargoNotEmpty,
    InDryDockRepair,
    BeingBoarded,
    NotOwned,
    AlreadyQueued,
}

/// <summary>
/// Plain facts about one inventory item, gathered from the game by <see cref="RecyclerService"/>
/// so the safety rules below can be tested without a running game.
/// </summary>
public struct RecyclerItemFacts
{
    public RecycleClass Class;
    /// <summary>The item instance is fitted to any ship the player owns or has captured.</summary>
    public bool IsEquipped;
    /// <summary>The inventory stack is marked favourite (vanilla star).</summary>
    public bool IsFavourite;
    /// <summary>The game protects the item: critical, mission or not sellable.</summary>
    public bool IsLocked;
    public Rarity Rarity;
    public int Level;
    public bool HasAspect;
}

/// <summary>Plain facts about one ship, gathered from the game by <see cref="RecyclerService"/>.</summary>
public struct RecyclerShipFacts
{
    /// <summary>The ship is in <c>GamePlayer.spaceShips</c> or <c>GamePlayer.capturedShips</c>.</summary>
    public bool IsOwned;
    public bool IsCaptured;
    public bool IsCurrentShip;
    /// <summary>The ship is in the Personal Fleet (<c>GamePlayer.activeFleet</c>).</summary>
    public bool InActiveFleet;
    /// <summary>Carrier, patrol, work bay, trade bay or Empire Fleet assignment.</summary>
    public bool IsAssigned;
    public bool AwayForRepairs;
    public bool OnMission;
    public bool HasShipCaptain;
    public bool HasOfficers;
    public bool HasFighters;
    public bool CargoEmpty;
    public bool InDryDockRepair;
    public bool BeingBoarded;
}

/// <summary>
/// Pure Recycler rules: safety guards, tier gates, yield maths and auto-rule matching.
/// Nothing here touches Unity or game state.
/// </summary>
public static class RecyclerRules
{
    public const float WholeCanisterEpsilon = 0.0001f;

    public static readonly int MaterialCount = Enum.GetValues(typeof(RefinedMaterial)).Length;

    /// <summary>
    /// Maps a vanilla item category to the Recycler input class.
    /// Gear (turrets, modules, boosters, defensive turrets) is Equipment; Salvage and Junk are Salvage;
    /// Forge-made refined products other than the raw Refined Material canisters are Parts.
    /// </summary>
    public static RecycleClass Classify(ItemCategory category, bool isRefinedCanister)
    {
        switch (category)
        {
            case ItemCategory.Turret:
            case ItemCategory.Module:
            case ItemCategory.Booster:
            case ItemCategory.DefensiveTurret:
                return RecycleClass.Equipment;
            case ItemCategory.Salvage:
            case ItemCategory.Junk:
                return RecycleClass.Salvage;
            case ItemCategory.RefinedProduct:
                return isRefinedCanister ? RecycleClass.None : RecycleClass.Part;
            default:
                return RecycleClass.None;
        }
    }

    /// <summary>
    /// Safety and tier check for one item. The safety guards (equipped, favourite, locked) are checked
    /// first and always refuse, whatever the tier or rule.
    /// </summary>
    public static RecycleRefusal EvaluateItem(in RecyclerItemFacts facts, int tier, int itemsMinTier = 1)
    {
        if (facts.IsEquipped) return RecycleRefusal.Equipped;
        if (facts.IsFavourite) return RecycleRefusal.Favourite;
        if (facts.IsLocked) return RecycleRefusal.Locked;
        if (facts.Class == RecycleClass.None || facts.Class == RecycleClass.Ship) return RecycleRefusal.NotRecyclable;
        if (tier < itemsMinTier) return RecycleRefusal.TierTooLow;
        return RecycleRefusal.None;
    }

    /// <summary>
    /// Safety and tier check for one ship (Shipbreaker Bay). Only spare hangar ships and captured
    /// ships with no fleet slot, assignment, officers, captain, fighters, cargo, mission or repair job qualify.
    /// </summary>
    public static RecycleRefusal EvaluateShip(in RecyclerShipFacts facts, int tier, int shipbreakerMinTier)
    {
        if (!facts.IsOwned) return RecycleRefusal.NotOwned;
        if (facts.IsCurrentShip) return RecycleRefusal.CurrentShip;
        if (facts.InActiveFleet) return RecycleRefusal.ActiveFleet;
        if (facts.IsAssigned) return RecycleRefusal.Assigned;
        if (facts.AwayForRepairs) return RecycleRefusal.AwayForRepairs;
        if (facts.OnMission) return RecycleRefusal.OnMission;
        if (facts.BeingBoarded) return RecycleRefusal.BeingBoarded;
        if (facts.InDryDockRepair) return RecycleRefusal.InDryDockRepair;
        if (!facts.IsCaptured)
        {
            if (facts.HasShipCaptain) return RecycleRefusal.HasShipCaptain;
            if (facts.HasOfficers) return RecycleRefusal.HasOfficers;
        }
        if (facts.HasFighters) return RecycleRefusal.HasFighters;
        // Captured hulls follow vanilla Dry Dock salvage, which ignores their hold; your own ships must be emptied first.
        if (!facts.IsCaptured && !facts.CargoEmpty) return RecycleRefusal.CargoNotEmpty;
        if (tier < shipbreakerMinTier) return RecycleRefusal.TierTooLow;
        return RecycleRefusal.None;
    }

    public static string Describe(RecycleRefusal refusal) => refusal switch
    {
        RecycleRefusal.None => "OK",
        RecycleRefusal.Equipped => "equipped on a ship",
        RecycleRefusal.Favourite => "marked favourite",
        RecycleRefusal.Locked => "locked (mission, critical or unsellable item)",
        RecycleRefusal.NotRecyclable => "not recyclable",
        RecycleRefusal.TierTooLow => "needs a higher Recycler tier",
        RecycleRefusal.CurrentShip => "your current flagship",
        RecycleRefusal.ActiveFleet => "in your Personal Fleet",
        RecycleRefusal.Assigned => "assigned (carrier, patrol, work bay or Empire Fleet)",
        RecycleRefusal.AwayForRepairs => "away for repairs",
        RecycleRefusal.OnMission => "tied to a mission",
        RecycleRefusal.HasShipCaptain => "has a Ship Captain seated",
        RecycleRefusal.HasOfficers => "has officers aboard",
        RecycleRefusal.HasFighters => "has fighters assigned to its hangar",
        RecycleRefusal.CargoNotEmpty => "cargo hold is not empty",
        RecycleRefusal.InDryDockRepair => "in a Dry Dock repair job",
        RecycleRefusal.BeingBoarded => "being boarded",
        RecycleRefusal.NotOwned => "no longer owned",
        RecycleRefusal.AlreadyQueued => "already queued",
        _ => refusal.ToString(),
    };

    /// <summary>
    /// Adds <paramref name="basisPerUnit"/> × <paramref name="units"/> × <paramref name="yieldFraction"/> to the
    /// fractional <paramref name="carry"/> buffer and returns the whole canisters it now holds per material.
    /// The remainder stays in <paramref name="carry"/> for the next job, so small inputs still add up.
    /// </summary>
    public static int[] ApplyYield(float[] basisPerUnit, int units, float yieldFraction, float[] carry)
    {
        if (carry == null || carry.Length < MaterialCount)
            throw new ArgumentException("carry must hold one slot per RefinedMaterial.", nameof(carry));

        var whole = new int[MaterialCount];
        if (basisPerUnit == null || units <= 0) return whole;

        float fraction = yieldFraction < 0f ? 0f : (yieldFraction > 1f ? 1f : yieldFraction);
        for (int i = 0; i < MaterialCount && i < basisPerUnit.Length; i++)
        {
            float add = basisPerUnit[i] * units * fraction;
            if (float.IsNaN(add) || float.IsInfinity(add) || add < 0f) add = 0f;
            float total = carry[i] + add;
            int canisters = (int)Math.Floor(total + WholeCanisterEpsilon);
            if (canisters < 0) canisters = 0;
            whole[i] = canisters;
            carry[i] = Math.Max(0f, total - canisters);
        }
        return whole;
    }

    /// <summary>
    /// Converts a credit value into a per-material amount, splitting the value evenly across
    /// <paramref name="basket"/> and dividing by each material's unit value.
    /// </summary>
    public static float[] ValueToBasis(double value, IReadOnlyList<RefinedMaterial> basket, Func<RefinedMaterial, float> unitValue)
    {
        var basis = new float[MaterialCount];
        if (value <= 0 || basket == null || basket.Count == 0 || unitValue == null) return basis;

        double share = value / basket.Count;
        foreach (var mat in basket)
        {
            float per = unitValue(mat);
            if (per <= 0f) continue;
            basis[(int)mat] += (float)(share / per);
        }
        return basis;
    }

    /// <summary>Total credit value of a per-material amount.</summary>
    public static double BasisValue(float[] basis, Func<RefinedMaterial, float> unitValue)
    {
        if (basis == null || unitValue == null) return 0;
        double total = 0;
        for (int i = 0; i < basis.Length && i < MaterialCount; i++)
            total += basis[i] * unitValue((RefinedMaterial)i);
        return total;
    }

    /// <summary>True when an Aspect is recovered for this roll (0..1).</summary>
    public static bool RollAspect(float chance, double roll, in RecyclerItemFacts facts, Rarity minRarity)
    {
        if (chance <= 0f || !facts.HasAspect || facts.Rarity < minRarity) return false;
        return roll < chance;
    }

    /// <summary>
    /// The Armory gear auto-rule: low-rarity, optionally low-level gear without an Aspect.
    /// Safety guards are applied separately by <see cref="EvaluateItem"/>.
    /// </summary>
    public static bool MatchesGearRule(in RecyclerItemFacts facts, Rarity maxRarity, int maxLevel)
    {
        if (facts.Class != RecycleClass.Equipment) return false;
        if (facts.HasAspect) return false;
        if (facts.Rarity > maxRarity) return false;
        if (maxLevel > 0 && facts.Level > maxLevel) return false;
        return true;
    }

    /// <summary>How many units of a stocked part sit above the user's floor and may be recycled.</summary>
    public static int SurplusAboveFloor(int inStock, int floor)
    {
        if (floor < 0) floor = 0;
        return inStock > floor ? inStock - floor : 0;
    }

    /// <summary>Job length in seconds before tier speed is applied.</summary>
    public static float BaseJobSeconds(RecycleClass cls, int units, int shipSize, float equipmentSecondsPerUnit, float materialSecondsPerUnit, float shipSecondsPerSize, float minJobSeconds)
    {
        if (units < 1) units = 1;
        float seconds = cls switch
        {
            RecycleClass.Equipment => equipmentSecondsPerUnit * units,
            RecycleClass.Part => materialSecondsPerUnit * units,
            RecycleClass.Salvage => materialSecondsPerUnit * units,
            RecycleClass.Ship => shipSecondsPerSize * Math.Max(1, shipSize),
            _ => minJobSeconds,
        };
        return Math.Max(Math.Max(1f, minJobSeconds), seconds);
    }
}

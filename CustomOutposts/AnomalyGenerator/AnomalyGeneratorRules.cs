using System;
using System.Collections.Generic;
using System.Globalization;

namespace CustomOutposts.AnomalyGenerator;

/// <summary>What an Anomaly Generator opens.</summary>
public enum AnomalyKind
{
    Rift = 0,
    Wormhole = 1,
}

/// <summary>Why an Anomaly Generator cannot open something right now. <see cref="None"/> means it can.</summary>
public enum AnomalyRefusal
{
    None = 0,
    Inactive,
    TierTooLow,
    TypeChoiceLocked,
    RiftAlreadyOpen,
    WormholeAlreadyOpen,
    OnCooldown,
    LevelTooLow,
    ExpeditionsLocked,
    NotEnoughCredits,
    NotEnoughMaterials,
    UnknownMaterial,
}

/// <summary>Credits plus the credit value of parts that one opening costs.</summary>
public readonly struct AnomalyPrice
{
    public readonly long Credits;
    public readonly float MaterialValue;

    public AnomalyPrice(long credits, float materialValue)
    {
        Credits = Math.Max(0L, credits);
        MaterialValue = float.IsNaN(materialValue) || materialValue < 0f ? 0f : materialValue;
    }
}

/// <summary>A Rift Site fleet restriction as plain numbers (ships allowed in, largest ship size class).</summary>
public readonly struct RiftSize
{
    public readonly int Ships;
    public readonly int MaxSize;

    public RiftSize(int ships, int maxSize)
    {
        Ships = ships;
        MaxSize = maxSize;
    }

    public override string ToString() => $"{Ships} x Size {MaxSize}";
}

/// <summary>
/// Pure Anomaly Generator rules: tier gates, caps and cooldowns, level maths, Rift size floors,
/// costs and the all-or-nothing material draw. Nothing here touches Unity or game state.
/// </summary>
public static class AnomalyGeneratorRules
{
    /// <summary>Rifts below this level are dormant (mirrors <c>RiftTuning.OpenLevel</c>).</summary>
    public const int RiftOpenLevel = 40;

    /// <summary>Expedition Wormholes never run below this level (mirrors <c>ExpeditionWormhole.ExpeditionLevel</c>).</summary>
    public const int ExpeditionMinLevel = 65;

    /// <summary>Largest fleet the game keeps a Rift for (mirrors <c>RiftTuning.MaxShips</c>; bigger Rifts are removed as outdated).</summary>
    public const int MaxRiftShips = 4;

    /// <summary>Largest ship size class the game keeps a Rift for (mirrors <c>RiftTuning.MaxSize</c> = Size6).</summary>
    public const int MaxRiftSize = 6;

    /// <summary>Smallest size class an industry (mining or salvage) Rift allows (mirrors <c>RiftRestrictionRoll.IndustryMinSize</c>).</summary>
    public const int IndustryMinSize = 2;

    /// <summary>Smallest fleet an industry Rift allows unless it is a heavy (Size 5+) Rift (mirrors <c>RiftRestrictionRoll</c>).</summary>
    public const int IndustryMinShips = 2;

    public const int HeavyMinSize = 5;

    public const double SecondsPerMinute = 60.0;

    // ---------------------------------------------------------------------
    // Tier gates and caps
    // ---------------------------------------------------------------------

    public static bool CanChooseRiftType(int tier, int chooseTypeMinTier) => tier >= Math.Max(1, chooseTypeMinTier);

    public static bool CanOpenWormhole(int tier, int wormholeMinTier) => tier >= Math.Max(1, wormholeMinTier);

    /// <summary>Active Rift Sites one generator may hold at once.</summary>
    public static int RiftCap(int tier) => tier >= 1 ? 1 : 0;

    /// <summary>Active Expedition Wormholes one generator may hold at once (1 from the wormhole tier, else 0).</summary>
    public static int WormholeCap(int tier, int wormholeMinTier) => CanOpenWormhole(tier, wormholeMinTier) ? 1 : 0;

    /// <summary>
    /// Checks the tier gate, the per-outpost cap and the cooldown for opening <paramref name="kind"/>.
    /// <paramref name="activeOfKind"/> is how many of that kind this generator already has open.
    /// </summary>
    public static AnomalyRefusal CheckSlot(AnomalyKind kind, int tier, int activeOfKind, double now, double cooldownUntil, int wormholeMinTier)
    {
        if (kind == AnomalyKind.Wormhole)
        {
            if (!CanOpenWormhole(tier, wormholeMinTier)) return AnomalyRefusal.TierTooLow;
            if (activeOfKind >= WormholeCap(tier, wormholeMinTier)) return AnomalyRefusal.WormholeAlreadyOpen;
        }
        else
        {
            if (tier < 1) return AnomalyRefusal.TierTooLow;
            if (activeOfKind >= RiftCap(tier)) return AnomalyRefusal.RiftAlreadyOpen;
        }

        if (now < cooldownUntil) return AnomalyRefusal.OnCooldown;
        return AnomalyRefusal.None;
    }

    /// <summary>Game time at which a slot closed at <paramref name="closedAt"/> can be used again.</summary>
    public static double CooldownEnd(double closedAt, float cooldownMinutes)
    {
        if (float.IsNaN(cooldownMinutes) || cooldownMinutes <= 0f) return closedAt;
        return closedAt + cooldownMinutes * SecondsPerMinute;
    }

    /// <summary>Game time at which something opened at <paramref name="openedAt"/> collapses.</summary>
    public static double CollapseAt(double openedAt, float collapseMinutes)
    {
        if (float.IsNaN(collapseMinutes) || collapseMinutes < 1f) collapseMinutes = 1f;
        return openedAt + collapseMinutes * SecondsPerMinute;
    }

    /// <summary>
    /// True when a generated Rift Site should collapse now. Never while a fleet is inside or at it;
    /// a cache that was earned but not yet collected holds it open for up to <paramref name="cacheGraceSeconds"/> more.
    /// </summary>
    public static bool ShouldCollapseRift(double now, double collapseAt, bool inUse, bool cacheWaiting, double cacheGraceSeconds)
    {
        if (inUse) return false;
        if (now < collapseAt) return false;
        if (cacheWaiting && now < collapseAt + Math.Max(0.0, cacheGraceSeconds)) return false;
        return true;
    }

    // ---------------------------------------------------------------------
    // Level
    // ---------------------------------------------------------------------

    /// <summary>
    /// Host system level plus the tier's boost when the player asks for it. With <paramref name="levelCap"/> above 0
    /// (the commander's level), the boost never lifts the level above that cap; it never drops below the system level.
    /// </summary>
    public static int EffectiveLevel(int systemLevel, int tierBoost, bool boostRequested, int levelCap = 0)
        => Math.Max(1, systemLevel + AppliedBoost(systemLevel, boostRequested ? tierBoost : 0, levelCap));

    /// <summary>The part of <paramref name="tierBoost"/> that actually applies under <paramref name="levelCap"/> (0 = no cap).</summary>
    public static int AppliedBoost(int systemLevel, int tierBoost, int levelCap = 0)
    {
        int boost = Math.Max(0, tierBoost);
        if (levelCap > 0) boost = Math.Min(boost, Math.Max(0, levelCap - systemLevel));
        return boost;
    }

    /// <summary>Level of a generated Expedition Wormhole: the boosted level, never below the game's expedition floor.</summary>
    public static int WormholeLevel(int systemLevel, int appliedBoost)
        => Math.Max(ExpeditionMinLevel, systemLevel + Math.Max(0, appliedBoost));

    /// <summary>True when a Rift Site of this level would be dormant (the game only opens Rifts from level 40).</summary>
    public static bool IsRiftLevelTooLow(int riftLevel) => riftLevel < RiftOpenLevel;

    // ---------------------------------------------------------------------
    // Rift size
    // ---------------------------------------------------------------------

    /// <summary>
    /// Raises the game's rolled Rift restriction to the tier's floor. The floor is first held to what the
    /// Rift's level allows (<paramref name="levelShipCap"/>, <paramref name="levelSizeCeiling"/>, the game's own
    /// caps) and to the hard maximum the game keeps Rifts at (4 ships, Size 6); the roll is never lowered.
    /// Mining and salvage Rifts keep the game's industry floors.
    /// </summary>
    public static RiftSize ApplySizeFloor(RiftSize rolled, int floorShips, int floorSize, int levelShipCap, int levelSizeCeiling, bool industry)
    {
        int shipCap = Clamp(levelShipCap, 1, MaxRiftShips);
        int sizeCap = Clamp(levelSizeCeiling, 1, MaxRiftSize);

        int ships = Math.Max(rolled.Ships, Math.Min(floorShips, shipCap));
        int size = Math.Max(rolled.MaxSize, Math.Min(floorSize, sizeCap));

        if (industry)
        {
            size = Math.Max(IndustryMinSize, size);
            ships = Math.Max(size >= HeavyMinSize ? 1 : IndustryMinShips, ships);
        }

        return new RiftSize(Clamp(ships, 1, MaxRiftShips), Clamp(size, 1, MaxRiftSize));
    }

    // ---------------------------------------------------------------------
    // Cost
    // ---------------------------------------------------------------------

    /// <summary>The tier price, raised by <paramref name="boostMultiplier"/> when the level boost is applied.</summary>
    public static AnomalyPrice ApplyBoost(AnomalyPrice basePrice, bool boosted, float boostMultiplier)
    {
        if (!boosted) return basePrice;
        double mult = float.IsNaN(boostMultiplier) || boostMultiplier < 1f ? 1.0 : boostMultiplier;
        return new AnomalyPrice(
            (long)Math.Round(basePrice.Credits * mult, MidpointRounding.AwayFromZero),
            (float)(basePrice.MaterialValue * mult));
    }

    /// <summary>
    /// Splits a credit value across weighted parts the way vanilla outpost costs do
    /// (<c>MaterialValueSplit.ToCounts</c>): count = round(value × weight / unit value). Parts that round to 0 are left out.
    /// </summary>
    public static Dictionary<string, int> MaterialCounts(float materialValue, IEnumerable<(string itemId, float weight)> parts, Func<string, float> unitValue)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (parts == null || unitValue == null || materialValue <= 0f || float.IsNaN(materialValue)) return counts;

        foreach (var (itemId, weight) in parts)
        {
            if (string.IsNullOrEmpty(itemId) || weight <= 0f || float.IsNaN(weight)) continue;
            float unit = unitValue(itemId);
            if (float.IsNaN(unit)) continue;
            int count = (int)Math.Round(materialValue * weight / Math.Max(1f, unit), MidpointRounding.ToEven);
            if (count <= 0) continue;
            counts.TryGetValue(itemId, out int existing);
            counts[itemId] = existing + count;
        }
        return counts;
    }

    /// <summary>
    /// Parses "Item Id:weight, Item Id:weight". Malformed entries are skipped; if nothing valid is left,
    /// <paramref name="fallbackCsv"/> is parsed instead.
    /// </summary>
    public static List<(string itemId, float weight)> ParseParts(string csv, string fallbackCsv = null)
    {
        var result = new List<(string, float)>();
        if (!string.IsNullOrWhiteSpace(csv))
        {
            foreach (string raw in csv.Split(','))
            {
                int colon = raw.LastIndexOf(':');
                if (colon <= 0) continue;
                string id = raw.Substring(0, colon).Trim();
                string w = raw.Substring(colon + 1).Trim();
                if (id.Length == 0) continue;
                if (!float.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out float weight)) continue;
                if (weight <= 0f || float.IsNaN(weight) || float.IsInfinity(weight)) continue;
                result.Add((id, weight));
            }
        }

        if (result.Count == 0 && fallbackCsv != null && !string.Equals(csv, fallbackCsv, StringComparison.Ordinal))
            return ParseParts(fallbackCsv, null);
        return result;
    }

    /// <summary>
    /// Plans an all-or-nothing draw of <paramref name="required"/> parts from <paramref name="sourcesInOrder"/>
    /// (outpost storage first, then connected Depots nearest first). Returns false, with the missing amounts in
    /// <paramref name="shortfall"/> and nothing in <paramref name="takePerSource"/>, if the sources together cannot cover the cost.
    /// </summary>
    public static bool TryPlanDraw(
        IReadOnlyDictionary<string, int> required,
        IReadOnlyList<IReadOnlyDictionary<string, int>> sourcesInOrder,
        out List<Dictionary<string, int>> takePerSource,
        out Dictionary<string, int> shortfall)
    {
        int sourceCount = sourcesInOrder?.Count ?? 0;
        var plan = new List<Dictionary<string, int>>(sourceCount);
        for (int i = 0; i < sourceCount; i++) plan.Add(new Dictionary<string, int>(StringComparer.Ordinal));
        shortfall = new Dictionary<string, int>(StringComparer.Ordinal);

        if (required != null)
        {
            foreach (var kv in required)
            {
                int remaining = kv.Value;
                if (remaining <= 0) continue;

                for (int i = 0; i < sourceCount && remaining > 0; i++)
                {
                    var source = sourcesInOrder[i];
                    if (source == null || !source.TryGetValue(kv.Key, out int have) || have <= 0) continue;
                    int take = Math.Min(have, remaining);
                    plan[i][kv.Key] = take;
                    remaining -= take;
                }

                if (remaining > 0) shortfall[kv.Key] = remaining;
            }
        }

        if (shortfall.Count > 0)
        {
            takePerSource = new List<Dictionary<string, int>>();
            return false;
        }

        takePerSource = plan;
        return true;
    }

    public static string Describe(AnomalyRefusal refusal) => refusal switch
    {
        AnomalyRefusal.None => "OK",
        AnomalyRefusal.Inactive => "the generator is raided or not under your control",
        AnomalyRefusal.TierTooLow => "needs a higher generator tier",
        AnomalyRefusal.TypeChoiceLocked => "choosing the Rift type needs a higher generator tier",
        AnomalyRefusal.RiftAlreadyOpen => "this generator already has a Rift Site open",
        AnomalyRefusal.WormholeAlreadyOpen => "this generator already has an Expedition Wormhole open",
        AnomalyRefusal.OnCooldown => "the generator is recharging",
        AnomalyRefusal.LevelTooLow => $"Rift Sites only open at level {RiftOpenLevel} or higher",
        AnomalyRefusal.ExpeditionsLocked => "Expeditions are not unlocked yet",
        AnomalyRefusal.NotEnoughCredits => "not enough credits",
        AnomalyRefusal.NotEnoughMaterials => "not enough parts in storage or connected Depots",
        AnomalyRefusal.UnknownMaterial => "a configured part does not exist",
        _ => refusal.ToString(),
    };

    private static int Clamp(int value, int min, int max) => value < min ? min : (value > max ? max : value);
}

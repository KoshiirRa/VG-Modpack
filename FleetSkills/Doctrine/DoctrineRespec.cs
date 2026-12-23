using Behaviour.UI.Spacestation;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Player;
using Source.Util;

namespace FleetSkills.Doctrine;

/// <summary>Respec rules (agreed spec, decisions 7-9): price, where it works, and what blocks it.</summary>
public static class DoctrineRespec
{
    public const string LocationRule = "Respec only works while docked at a station in your empire or at an outpost you control (leased outposts count).";

    public static RespecCost GetCost(DoctrineState state)
    {
        var player = GamePlayer.current;
        if (state == null || player == null) return default;
        int level = player.effectiveLevel;
        return DoctrineMath.ComputeRespecCost(
            state.SpentPoints,
            GameMath.CostMultiplier(level),
            GameMath.CostMultiplier(DoctrineMath.RespecReferenceLevel),
            Plugin.Settings?.DoctrineRespecCostMultiplier.Value ?? 1f);
    }

    /// <summary>
    /// The player is docked (same rule as vanilla skill respec: <c>SpaceStationInterior.instance != null</c>)
    /// at a station they own (any <c>PlayerStation</c>, including leased outposts in another faction's system)
    /// or at a station in a system their empire holds.
    /// </summary>
    public static bool IsAtEligibleStation(out string stationName)
    {
        stationName = null;
        var player = GamePlayer.current;
        if (player == null || SpaceStationInterior.instance == null) return false;
        if (!(player.currentPointOfInterest is SpaceStation station)) return false;
        stationName = station.name;
        if (station.faction == Faction.player) return true;
        return station.system != null && station.system.faction == Faction.player;
    }

    /// <summary>A short, stable code for why respec is blocked ("ok" when allowed). Used to detect UI changes.</summary>
    public static string GetBlockCode(DoctrineState state, RespecCost cost)
    {
        var player = GamePlayer.current;
        if (player == null || state == null) return "nogame";
        if (state.SpentPoints <= 0) return "nothing";
        if (!IsAtEligibleStation(out _)) return "location";
        bool shortCredits = cost.Credits > 0 && player.credits < cost.Credits;
        bool shortMarks = cost.Marks > 0 && player.vanguardMarks < cost.Marks;
        if (shortCredits || shortMarks) return (shortCredits ? "credits" : "") + (shortMarks ? "marks" : "");
        return "ok";
    }

    /// <summary>Returns null when respec is allowed now, otherwise the reason it is blocked.</summary>
    public static string GetBlockReason(DoctrineState state, RespecCost cost)
    {
        var player = GamePlayer.current;
        if (player == null || state == null) return "No game loaded.";
        if (state.IsUnsupported) return DoctrineState.UnsupportedReason;
        if (state.SpentPoints <= 0) return "No Doctrine Points spent.";
        if (!IsAtEligibleStation(out _)) return LocationRule;

        bool shortCredits = cost.Credits > 0 && player.credits < cost.Credits;
        bool shortMarks = cost.Marks > 0 && player.vanguardMarks < cost.Marks;
        if (shortCredits && shortMarks)
            return $"Not enough credits ({GameMath.FormatNumber(player.credits)} / {GameMath.FormatNumber(cost.Credits)}) or Vanguard Marks ({GameMath.FormatNumber(player.vanguardMarks)} / {GameMath.FormatNumber(cost.Marks)}).";
        if (shortCredits)
            return $"Not enough credits ({GameMath.FormatNumber(player.credits)} / {GameMath.FormatNumber(cost.Credits)}).";
        if (shortMarks)
            return $"Not enough Vanguard Marks ({GameMath.FormatNumber(player.vanguardMarks)} / {GameMath.FormatNumber(cost.Marks)}).";
        return null;
    }

    public static string DescribeCost(RespecCost cost)
    {
        if (cost.IsGrace) return $"Free while {DoctrineMath.FreeRespecMaxSpentPoints} or fewer points are spent.";
        if (cost.IsFreeByConfig) return "Free (DoctrineRespecCostMultiplier = 0).";
        if (cost.IsFree) return "Free.";
        return $"{GameMath.FormatNumber(cost.Credits)} credits and {GameMath.FormatNumber(cost.Marks)} Vanguard Marks.";
    }

    /// <summary>Charges the cost and clears every rank. Re-checks every rule; returns false (with a reason) when blocked.</summary>
    public static bool TryExecute(out string message)
    {
        var state = DoctrineRuntime.Current;
        var player = GamePlayer.current;
        var cost = GetCost(state);
        string block = GetBlockReason(state, cost);
        if (block != null)
        {
            message = block;
            return false;
        }

        if (cost.Credits > 0) player.RemoveCredits(cost.Credits, "Other");
        if (cost.Marks > 0) player.vanguardMarks -= cost.Marks;

        int refunded = state.ResetAll();
        Plugin.Debug($"Respec: refunded {refunded} points for {cost.Credits} credits and {cost.Marks} Marks.");
        message = $"Empire Doctrine reset. {refunded} Doctrine Points refunded.";
        return true;
    }
}

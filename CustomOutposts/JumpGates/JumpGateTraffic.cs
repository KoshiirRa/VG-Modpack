using System;
using System.Collections.Generic;
using Source.Galaxy;

namespace CustomOutposts.JumpGates;

/// <summary>
/// Who is planning a route right now. The game's NPC route finding (<c>GalaxyMapData.GetJumpPath</c> /
/// <c>GetJumpDistance(s)</c> with <c>npcTraffic: true</c>) does not say whose route it is, so the faction planners,
/// fleet movement and NPC delivery code are wrapped to push their faction here while they run. A player gate lets
/// NPC-routed traffic through only when the faction on top is the player or an ally; with no faction known it stays
/// shut, so neutral and hostile traffic is blocked by default.
/// Player-side routing (your ships, wingmen, trade and supply convoys, Empire fleets) uses
/// <c>npcTraffic: false</c> and only needs the gate to be open.
/// </summary>
public static class JumpGateTraffic
{
    [ThreadStatic] private static List<Faction> _stack;

    public static Faction Current
    {
        get
        {
            var stack = _stack;
            return stack == null || stack.Count == 0 ? null : stack[stack.Count - 1];
        }
    }

    public static void Push(Faction faction)
    {
        (_stack ??= new List<Faction>()).Add(faction);
    }

    public static void Pop()
    {
        var stack = _stack;
        if (stack != null && stack.Count > 0) stack.RemoveAt(stack.Count - 1);
    }

    public static TravellerStanding Classify(Faction faction)
    {
        if (faction == null) return TravellerStanding.Unknown;
        if (faction == Faction.player) return TravellerStanding.Player;
        try
        {
            bool enemy = Faction.player.IsEnemy(faction);
            var min = Plugin.JumpGateConfig?.AlliedMinReputation.Value ?? ReputationLevel.Friendly;
            bool allied = !enemy && faction.ReputationIsAtLeast(min, Faction.player);
            return JumpGateRules.Classify(true, false, enemy, allied);
        }
        catch
        {
            // Faction data not loaded (main menu, mid-load): treat as unknown, which keeps the gate shut to NPCs.
            return TravellerStanding.Unknown;
        }
    }

    /// <summary>Whether NPC-routed traffic for the faction currently planning may use a player gate.</summary>
    public static bool AllowsCurrentNpcTraffic()
        => JumpGateRules.IsNpcTrafficAllowed(Classify(Current), Plugin.JumpGateConfig?.AllowAlliedTraffic.Value ?? true);
}

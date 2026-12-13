using System;
using System.Collections.Generic;
using Source.Galaxy.POI;
using Source.Player;
using UnityEngine;

namespace CustomOutposts.Barracks;

/// <summary>
/// Zero-dependency reflection bridge queried by EchoMonitor to display Crew Barracks status on the Empire &amp; Refining tab.
/// </summary>
public static class CrewBarracksTelemetryBridge
{
    public static Dictionary<string, object> GetBarracksTelemetry(PlayerStation station)
    {
        if (station == null || !CrewBarracksService.IsBarracks(station))
            return null;

        var cfg = Plugin.BarracksConfig;
        if (cfg == null) return null;

        var state = CrewBarracksService.GetOrCreateState(station);
        bool active = CrewBarracksService.IsActiveBarracks(station);
        float interval = Math.Max(10f, cfg.GetRecruitIntervalSec(station.tier));
        double nextSec = Math.Max(0.0, interval - state.RecruitTimer);
        int activeTargets = 0;
        foreach (var kv in state.RoleTargets)
        {
            if (kv.Value > 0) activeTargets++;
        }

        return new Dictionary<string, object>
        {
            { "active", active },
            { "reserveCapBonus", cfg.GetReserveCapBonus(station.tier) },
            { "hireDiscountPct", Mathf.RoundToInt(cfg.GetHireDiscount(station.tier) * 100f) },
            { "passiveEnabled", state.PassiveEnabled },
            { "autoReplenishEnabled", state.AutoReplenishEnabled },
            { "pausedLowCredits", state.PausedLowCredits },
            { "pausedReserveFull", state.PausedReserveFull },
            { "activeRoleTargets", activeTargets },
            { "nextRecruitSeconds", nextSec },
            { "recruitIntervalSeconds", (double)interval },
            { "totalRecruited", state.TotalRecruited },
            { "totalReplenished", state.TotalReplenished },
            { "lastNote", state.LastNote ?? string.Empty },
            { "reserveUsed", GamePlayer.current?.unassignedCrew?.totalCrew ?? 0 },
            { "reserveMax", GamePlayer.current?.maxReserve ?? 0 },
        };
    }
}

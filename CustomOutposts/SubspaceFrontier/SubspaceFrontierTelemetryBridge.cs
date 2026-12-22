using System;
using System.Collections.Generic;
using System.Linq;
using CustomOutposts.AnomalyGenerator;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Player;

namespace CustomOutposts.SubspaceFrontier;

/// <summary>
/// Zero-dependency reflection bridge queried by EchoMonitor to show the Subspace Frontier on the Empire &amp; Refining
/// tab. Read-only: it never starts, changes or cancels a chart. Only the anchoring generator reports (or, before any
/// chart, the generators that could anchor), so the Frontier shows once.
/// </summary>
public static class SubspaceFrontierTelemetryBridge
{
    public const string StatusIdle = "Idle";
    public const string StatusCharting = "Charting";
    public const string StatusPaused = "Paused";
    public const string StatusFull = "Full";

    public static Dictionary<string, object> GetSubspaceFrontierTelemetry(PlayerStation station)
    {
        var cfg = Plugin.FrontierConfig;
        if (station == null || cfg == null || !AnomalyGeneratorService.IsGenerator(station)) return null;
        if (station.tier < cfg.GetRequiredTier()) return null;

        var state = SubspaceFrontierService.State;
        bool anchor = state != null && state.AnchorStationGuid == station.guid;
        if (state != null && !string.IsNullOrEmpty(state.AnchorStationGuid) && !anchor) return null;

        var gp = GamePlayer.current;
        double now = gp?.elapsedTime ?? 0.0;
        bool operating = state == null || SubspaceFrontierService.IsHostOperating(state, GalaxyMapData.current);

        var counts = new Dictionary<string, int>();
        if (state != null)
        {
            foreach (var system in state.Systems)
            {
                string name = SubspaceFrontierRules.Describe(system.Specialty);
                counts[name] = counts.TryGetValue(name, out int n) ? n + 1 : 1;
            }
        }

        return BuildTelemetry(
            anchor,
            AnomalyGeneratorService.IsActiveGenerator(station),
            state?.ChartedCount ?? 0,
            cfg.GetMaxSystems(),
            counts,
            state?.Job,
            operating,
            now,
            state?.LastNote ?? string.Empty);
    }

    /// <summary>Builds the telemetry dictionary from plain values, so it can be tested without a game.</summary>
    public static Dictionary<string, object> BuildTelemetry(
        bool anchored,
        bool active,
        int systemsCharted,
        int maxSystems,
        IReadOnlyDictionary<string, int> specialtyCounts,
        FrontierChartJob job,
        bool hostOperating,
        double now,
        string lastNote)
    {
        string status;
        double progressPct = 0.0;
        double etaSeconds = -1.0;
        if (job != null)
        {
            status = hostOperating ? StatusCharting : StatusPaused;
            progressPct = Math.Round(AnomalyGeneratorTelemetryBridge.SpanProgressPct(now, job.StartedAt, job.EndsAt), 1);
            etaSeconds = Math.Max(0.0, job.EndsAt - now);
        }
        else
        {
            status = systemsCharted >= Math.Max(0, maxSystems) && systemsCharted > 0 ? StatusFull : StatusIdle;
        }

        string specialties = specialtyCounts == null || specialtyCounts.Count == 0
            ? string.Empty
            : string.Join(", ", specialtyCounts.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Value} {kv.Key}"));

        return new Dictionary<string, object>
        {
            { "anchored", anchored },
            { "active", active },
            { "status", status },
            { "systemsCharted", Math.Max(0, systemsCharted) },
            { "maxSystems", Math.Max(0, maxSystems) },
            { "specialties", specialties },
            { "linkOpen", hostOperating },
            { "chartIndex", job?.Index ?? 0 },
            { "chartSpecialty", job != null ? SubspaceFrontierRules.Describe(job.Specialty) : string.Empty },
            { "chartLevel", job?.Level ?? 0 },
            { "progressPct", progressPct },
            { "etaSeconds", etaSeconds },
            { "lastNote", lastNote ?? string.Empty },
        };
    }
}

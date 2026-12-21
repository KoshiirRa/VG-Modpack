using System;
using System.Collections.Generic;
using Source.Galaxy.POI;
using UnityEngine;

namespace CustomOutposts.Recycler;

/// <summary>
/// Zero-dependency reflection bridge queried by EchoMonitor to show Recycler status and running jobs
/// on the Empire &amp; Refining tab. Read-only: it never changes Recycler state.
/// </summary>
public static class RecyclerTelemetryBridge
{
    public static Dictionary<string, object> GetRecyclerTelemetry(PlayerStation station)
    {
        if (station == null || !RecyclerService.IsRecycler(station))
            return null;

        var cfg = Plugin.RecyclerConfig;
        if (cfg == null) return null;

        RecyclerService.TryGetState(station.guid, out var state);
        state ??= new RecyclerState();

        return BuildTelemetry(
            state,
            RecyclerService.IsActiveRecycler(station),
            cfg.GetYield(station.tier),
            cfg.GetJobSlots(station.tier),
            cfg.GetSpeed(station.tier),
            cfg.GetMaxQueuedJobs());
    }

    /// <summary>Builds the telemetry dictionary from plain values, so it can be tested without a game.</summary>
    public static Dictionary<string, object> BuildTelemetry(RecyclerState state, bool active, float yieldFraction, int slots, float speed, int maxQueued)
    {
        state ??= new RecyclerState();
        if (slots < 1) slots = 1;
        if (speed <= 0f) speed = 1f;

        var jobs = new List<Dictionary<string, object>>();
        int running = 0;
        for (int i = 0; i < state.Jobs.Count; i++)
        {
            var job = state.Jobs[i];
            if (job == null) continue;
            bool isRunning = i < slots;
            if (isRunning) running++;
            double remaining = Math.Max(0.0, job.Duration - job.Elapsed) / speed;
            jobs.Add(new Dictionary<string, object>
            {
                { "label", job.Label ?? string.Empty },
                { "kind", job.Class.ToString() },
                { "running", isRunning },
                { "progressPct", Math.Round(job.Progress * 100.0, 1) },
                { "etaSeconds", isRunning && !job.WaitingForSpace ? remaining : -1.0 },
                { "waitingForSpace", job.WaitingForSpace },
                { "auto", job.FromAutoRule },
            });
        }

        var autoRules = new List<string>();
        if (state.AutoGearEnabled) autoRules.Add("Gear");
        if (state.AutoSalvageEnabled) autoRules.Add("Salvage");
        if (state.AutoPartsEnabled) autoRules.Add("Parts");

        return new Dictionary<string, object>
        {
            { "active", active },
            { "yieldPct", Mathf.RoundToInt(yieldFraction * 100f) },
            { "jobSlots", slots },
            { "speed", (double)speed },
            { "queued", state.Jobs.Count },
            { "running", running },
            { "waiting", state.Jobs.Count - running },
            { "maxQueued", maxQueued },
            { "pausedStorageFull", state.PausedStorageFull },
            { "autoRules", string.Join(", ", autoRules) },
            { "totalItemsRecycled", state.TotalItemsRecycled },
            { "totalShipsBroken", state.TotalShipsBroken },
            { "totalCanistersProduced", state.TotalCanistersProduced },
            { "totalAspectsRecovered", state.TotalAspectsRecovered },
            { "lastNote", state.LastNote ?? string.Empty },
            { "jobs", jobs },
        };
    }
}

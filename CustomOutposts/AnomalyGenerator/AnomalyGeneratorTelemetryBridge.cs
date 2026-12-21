using System;
using System.Collections.Generic;
using Source.Galaxy.POI;
using Source.Player;
using Source.Util;

namespace CustomOutposts.AnomalyGenerator;

/// <summary>Plain facts about one open Rift Site or Wormhole, gathered from the game for the telemetry bridge.</summary>
public struct AnomalyOpenInfo
{
    public bool Open;
    /// <summary>Display name, e.g. "Combat Rift" or "Expedition Wormhole".</summary>
    public string Label;
    public int Level;
    /// <summary>Rift fleet restriction text, e.g. "2 ships up to Size 3" (empty for Wormholes).</summary>
    public string Restriction;
    public double OpenedAt;
    public double CollapseAt;
    /// <summary>A fleet is inside or at it (Rifts), or it has been entered (Wormholes).</summary>
    public bool InUse;
    /// <summary>Has no collapse time any more (an entered Wormhole stays open until the expedition ends).</summary>
    public bool NoExpiry;
    /// <summary>Rift Sites: an earned cache is waiting to be collected at the entry rift.</summary>
    public bool CacheWaiting;
}

/// <summary>
/// Zero-dependency reflection bridge queried by EchoMonitor to show Anomaly Generator status on the
/// Empire &amp; Refining tab. Read-only: it never changes generator state or opens / closes anything.
/// </summary>
public static class AnomalyGeneratorTelemetryBridge
{
    public const string StatusOpen = "Open";
    public const string StatusReady = "Ready";
    public const string StatusRecharging = "Recharging";
    public const string StatusLocked = "Locked";

    public static Dictionary<string, object> GetAnomalyGeneratorTelemetry(PlayerStation station)
    {
        if (station == null || !AnomalyGeneratorService.IsGenerator(station))
            return null;

        var cfg = Plugin.AnomalyConfig;
        if (cfg == null) return null;

        var gp = GamePlayer.current;
        double now = gp?.elapsedTime ?? 0.0;
        int tier = station.tier;
        AnomalyGeneratorService.TryGetState(station.guid, out var state);

        var riftInfo = new AnomalyOpenInfo();
        var rift = AnomalyGeneratorService.FindRift(station);
        if (rift != null)
        {
            var tag = AnomalyGeneratorService.GetTag(rift);
            riftInfo = new AnomalyOpenInfo
            {
                Open = true,
                Label = Translation.Translate(Rift.TypeKey(rift.riftType)) ?? rift.riftType + " Rift",
                Level = rift.level,
                Restriction = rift.restriction?.Describe() ?? string.Empty,
                OpenedAt = tag?.OpenedAt ?? now,
                CollapseAt = tag?.CollapseAt ?? now,
                InUse = gp != null && RiftShifts.IsInUse(rift, gp),
                CacheWaiting = rift.cacheWaiting,
            };
        }

        var wormholeInfo = new AnomalyOpenInfo();
        var wormhole = AnomalyGeneratorService.FindWormhole(station);
        if (wormhole != null)
        {
            var tag = AnomalyGeneratorService.GetTag(wormhole);
            wormholeInfo = new AnomalyOpenInfo
            {
                Open = true,
                Label = "Expedition Wormhole",
                Level = wormhole.ExpeditionLevel,
                Restriction = string.Empty,
                OpenedAt = tag?.OpenedAt ?? now,
                CollapseAt = wormhole.collapseTime,
                InUse = wormhole.used,
                NoExpiry = wormhole.used || wormhole.unlockWormhole,
            };
        }

        return BuildTelemetry(
            state,
            AnomalyGeneratorService.IsActiveGenerator(station),
            tier,
            AnomalyGeneratorService.GetSystemLevel(station),
            cfg.GetLevelBoost(tier),
            AnomalyGeneratorRules.CanOpenWormhole(tier, cfg.GetWormholeMinTier()),
            riftInfo,
            wormholeInfo,
            now,
            cfg.GetRiftCooldownMinutes(tier),
            cfg.GetWormholeCooldownMinutes(tier));
    }

    /// <summary>Builds the telemetry dictionary from plain values, so it can be tested without a game.</summary>
    public static Dictionary<string, object> BuildTelemetry(
        AnomalyGeneratorState state,
        bool active,
        int tier,
        int systemLevel,
        int levelBoost,
        bool wormholeAvailable,
        AnomalyOpenInfo rift,
        AnomalyOpenInfo wormhole,
        double now,
        float riftCooldownMinutes,
        float wormholeCooldownMinutes)
    {
        state ??= new AnomalyGeneratorState();

        return new Dictionary<string, object>
        {
            { "active", active },
            { "tier", tier },
            { "systemLevel", systemLevel },
            { "levelBoost", Math.Max(0, levelBoost) },
            { "boostSelected", state.BoostSelected && levelBoost > 0 },
            { "rift", BuildSlot(rift, available: true, state.RiftCooldownUntil, riftCooldownMinutes, now) },
            { "wormhole", BuildSlot(wormhole, wormholeAvailable || wormhole.Open, state.WormholeCooldownUntil, wormholeCooldownMinutes, now) },
            { "totalRiftsOpened", state.TotalRiftsOpened },
            { "totalWormholesOpened", state.TotalWormholesOpened },
            { "totalCreditsSpent", (double)state.TotalCreditsSpent },
            { "lastNote", state.LastNote ?? string.Empty },
        };
    }

    private static Dictionary<string, object> BuildSlot(AnomalyOpenInfo info, bool available, double cooldownUntil, float cooldownMinutes, double now)
    {
        string status;
        double progressPct;
        double etaSeconds;
        bool heldOpen = false;

        if (info.Open)
        {
            status = StatusOpen;
            heldOpen = !info.NoExpiry && now >= info.CollapseAt && (info.InUse || info.CacheWaiting);
            progressPct = Round1(SpanProgressPct(now, info.OpenedAt, info.CollapseAt));
            // Held open past its time by a fleet or a waiting cache, or an entered Wormhole: no fixed end.
            etaSeconds = info.NoExpiry || heldOpen ? -1.0 : Math.Max(0.0, info.CollapseAt - now);
        }
        else if (!available)
        {
            status = StatusLocked;
            progressPct = 0.0;
            etaSeconds = -1.0;
        }
        else if (now < cooldownUntil)
        {
            status = StatusRecharging;
            double start = cooldownUntil - Math.Max(0.0, cooldownMinutes) * AnomalyGeneratorRules.SecondsPerMinute;
            progressPct = Round1(SpanProgressPct(now, Math.Min(start, now), cooldownUntil));
            etaSeconds = cooldownUntil - now;
        }
        else
        {
            status = StatusReady;
            progressPct = 0.0;
            etaSeconds = -1.0;
        }

        return new Dictionary<string, object>
        {
            { "status", status },
            { "label", info.Open ? info.Label ?? string.Empty : string.Empty },
            { "level", info.Open ? info.Level : 0 },
            { "restriction", info.Open ? info.Restriction ?? string.Empty : string.Empty },
            { "inUse", info.Open && info.InUse },
            { "cacheWaiting", info.Open && info.CacheWaiting },
            { "heldOpen", heldOpen },
            { "progressPct", progressPct },
            { "etaSeconds", etaSeconds },
        };
    }

    /// <summary>How far <paramref name="now"/> is through [start, end], as 0-100.</summary>
    public static double SpanProgressPct(double now, double start, double end)
    {
        if (end <= start) return now >= end ? 100.0 : 0.0;
        double pct = (now - start) * 100.0 / (end - start);
        return pct < 0.0 ? 0.0 : (pct > 100.0 ? 100.0 : pct);
    }

    private static double Round1(double value) => Math.Round(value, 1);
}

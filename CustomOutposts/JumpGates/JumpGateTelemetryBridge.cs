using System;
using System.Collections.Generic;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Player;

namespace CustomOutposts.JumpGates;

/// <summary>Plain facts about one link of a Jump Gate Outpost, gathered from the game for the telemetry bridge.</summary>
public struct JumpLinkTelemetryInfo
{
    public string PartnerGuid;
    /// <summary>False when the partner outpost is gone or no longer yours (the link closes on the next reconcile).</summary>
    public bool PartnerFound;
    public string PartnerSystem;
    public string PartnerSector;
    public int PartnerTier;
    /// <summary>Both gate POIs of the link exist.</summary>
    public bool GatesPresent;
    /// <summary>Both gates are open (false while either end is raided).</summary>
    public bool Open;
    /// <summary>Sector hops between the two outposts (-1 = not connected by the game's sector gates).</summary>
    public int SectorHops;
    public double CreatedAt;
}

/// <summary>
/// Zero-dependency reflection bridge queried by EchoMonitor to show Jump Gate Outpost links on the
/// Empire &amp; Refining tab. Read-only: it never creates state, makes or breaks links, or touches gates.
/// </summary>
public static class JumpGateTelemetryBridge
{
    public const string StatusOpen = "Open";
    public const string StatusLocked = "Locked";
    public const string StatusRebuilding = "Rebuilding";
    public const string StatusMissing = "Missing";

    public static Dictionary<string, object> GetJumpGateTelemetry(PlayerStation station)
    {
        if (station == null || !JumpGateService.IsJumpGate(station))
            return null;

        var cfg = Plugin.JumpGateConfig;
        if (cfg == null) return null;

        int tier = station.tier;
        double now = GamePlayer.current?.elapsedTime ?? 0.0;
        JumpGateService.TryGetState(station.guid, out var state);

        var links = new List<JumpLinkTelemetryInfo>();
        if (state != null)
        {
            foreach (var link in state.Links)
            {
                var partner = JumpGateService.FindStation(link.PartnerStationGuid);
                bool found = JumpGateService.IsJumpGate(partner) && partner.faction == Faction.player && partner.system != null;
                var gate = FindGate(station, link);
                PlayerJumpGate partnerGate = null;
                if (found && JumpGateService.TryGetState(partner.guid, out var partnerState))
                    partnerGate = FindGate(partner, partnerState.FindLink(station.guid));

                links.Add(new JumpLinkTelemetryInfo
                {
                    PartnerGuid = link.PartnerStationGuid,
                    PartnerFound = found,
                    PartnerSystem = found ? partner.system?.name ?? string.Empty : string.Empty,
                    PartnerSector = found ? partner.system?.sector?.name ?? string.Empty : string.Empty,
                    PartnerTier = found ? partner.tier : 0,
                    GatesPresent = gate != null && partnerGate != null,
                    Open = gate != null && partnerGate != null && gate.IsOpen && partnerGate.IsOpen,
                    SectorHops = found ? JumpGateService.GetSectorHops(station.system, partner.system) : -1,
                    CreatedAt = link.CreatedAt,
                });
            }
        }

        return BuildTelemetry(
            state,
            JumpGateService.IsActive(station),
            tier,
            cfg.GetMaxLinks(tier),
            cfg.GetRangeHops(tier),
            links,
            now);
    }

    private static PlayerJumpGate FindGate(PlayerStation owner, JumpLinkRecord link)
    {
        if (owner?.system == null || link == null || string.IsNullOrEmpty(link.GateGuid)) return null;
        return owner.system.GetPoiWithId(link.GateGuid) as PlayerJumpGate;
    }

    /// <summary>Builds the telemetry dictionary from plain values, so it can be tested without a game.</summary>
    public static Dictionary<string, object> BuildTelemetry(
        JumpGateState state,
        bool active,
        int tier,
        int maxLinks,
        int rangeHops,
        IReadOnlyList<JumpLinkTelemetryInfo> links,
        double now)
    {
        state ??= new JumpGateState();
        links ??= Array.Empty<JumpLinkTelemetryInfo>();

        var rows = new List<Dictionary<string, object>>();
        int open = 0;
        foreach (var link in links)
        {
            string status = !link.PartnerFound ? StatusMissing
                : !link.GatesPresent ? StatusRebuilding
                : link.Open ? StatusOpen
                : StatusLocked;
            if (status == StatusOpen) open++;

            rows.Add(new Dictionary<string, object>
            {
                { "partnerGuid", link.PartnerGuid ?? string.Empty },
                { "partnerSystem", link.PartnerSystem ?? string.Empty },
                { "partnerSector", link.PartnerSector ?? string.Empty },
                { "partnerTier", link.PartnerTier },
                { "status", status },
                { "sectorHops", link.SectorHops },
                { "hopsText", JumpGateService.DescribeHops(link.SectorHops) },
                { "linkedSeconds", link.CreatedAt > 0.0 ? Math.Max(0.0, now - link.CreatedAt) : -1.0 },
            });
        }

        int max = Math.Max(0, maxLinks);
        return new Dictionary<string, object>
        {
            { "active", active },
            { "tier", tier },
            { "maxLinks", max },
            { "linkCount", rows.Count },
            { "openLinks", open },
            { "rangeHops", rangeHops < 0 ? JumpGateRules.GalaxyWide : rangeHops },
            { "rangeText", JumpGateRules.DescribeRange(rangeHops) },
            { "slotsUsedPct", max > 0 ? Math.Round(Math.Min(100.0, rows.Count * 100.0 / max), 1) : 0.0 },
            { "totalLinksMade", state.TotalLinksMade },
            { "totalCreditsSpent", (double)state.TotalCreditsSpent },
            { "links", rows },
        };
    }
}
